using System;
using System.Collections.Generic;
using System.IO;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Validates auto-attach.request.json against the prepared attachment before any
    /// UI action. Only the prepared script at &lt;sessionDir&gt;\attach-watcher.py can
    /// ever be opened; request.scriptPath must normalise to exactly that path.
    /// </summary>
    internal static class RequestValidator
    {
        public const long NowProviderSkewMs = 0;

        /// <summary>Returns null when valid, otherwise a human-readable invalid_request message.</summary>
        public static string Validate(AttachRequest req, string sessionDir, string sessionRoot, long nowMs,
            out AttachmentInfo attachment)
        {
            attachment = null;
            if (req == null) return "Request is not a valid JSON object.";

            // 1. protocol
            if (req.Protocol != AgentInfo.Protocol)
            {
                return "Unsupported request protocol (expected 1).";
            }

            // 2. requestId: non-empty GUID-like identifier
            Guid parsedGuid;
            if (string.IsNullOrEmpty(req.RequestId) || req.RequestId.Length > 64 || !Guid.TryParse(req.RequestId, out parsedGuid))
            {
                return "requestId is missing or is not a GUID.";
            }

            // 3. deadline
            if (!req.HasDeadline || req.Deadline <= 0)
            {
                return "Request deadline is missing or invalid.";
            }
            if (req.Deadline <= nowMs)
            {
                return "Request has expired before it could be processed (deadline " + Clock.Iso(req.Deadline) + ").";
            }

            // 4. session identity and directory binding
            string dirName = "";
            try { dirName = Path.GetFileName(sessionDir); } catch (Exception) { dirName = ""; }
            if (!PathUtil.IsHex24(dirName))
            {
                return "Session directory name is not a valid 24-character lowercase hex session id.";
            }
            if (!PathUtil.IsHex24(req.SessionId) || !string.Equals(req.SessionId, dirName, StringComparison.Ordinal))
            {
                return "Request sessionId is invalid or does not match the session directory.";
            }
            string normalizedDir = PathUtil.Normalize(sessionDir);
            string normalizedRoot = PathUtil.Normalize(sessionRoot);
            string parent = "";
            try { parent = PathUtil.Normalize(Path.GetDirectoryName(normalizedDir)); } catch (Exception) { parent = ""; }
            if (!string.Equals(parent, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return "Session directory is not a direct child of the session root.";
            }
            if (PathUtil.IsExistingReparsePoint(normalizedDir))
            {
                return "Session directory must not be a symbolic link or reparse point.";
            }
            if (!File.Exists(Path.Combine(normalizedDir, FileNames.Attachment)))
            {
                return "attachment.json is missing from the session directory.";
            }

            // 5. request path fields
            if (string.IsNullOrEmpty(req.IpcDir) || !PathUtil.IsRooted(req.IpcDir))
            {
                return "Request ipcDir is missing or not an absolute path.";
            }
            if (!PathUtil.SamePath(req.IpcDir, normalizedDir))
            {
                return "Request ipcDir does not match the session directory.";
            }
            if (string.IsNullOrEmpty(req.ProjectFilePath) || !PathUtil.IsRooted(req.ProjectFilePath))
            {
                return "Request projectFilePath is missing or not an absolute path.";
            }
            if (string.IsNullOrEmpty(req.CodesysPath) || !PathUtil.IsRooted(req.CodesysPath))
            {
                return "Request codesysPath is missing or not an absolute path.";
            }
            if (string.IsNullOrEmpty(req.ProfileName))
            {
                return "Request profileName is missing.";
            }
            if (string.IsNullOrEmpty(req.ScriptPath) || !PathUtil.IsRooted(req.ScriptPath))
            {
                return "Request scriptPath is missing or not an absolute path.";
            }

            // 6. attachment.json: bound to the same session and the same project/executable
            bool tooLarge;
            string attachmentText = Storage.ReadTextLimited(Path.Combine(normalizedDir, FileNames.Attachment), 256 * 1024, out tooLarge);
            if (attachmentText == null)
            {
                return tooLarge ? "attachment.json is too large." : "attachment.json could not be read or is not valid UTF-8.";
            }
            Dictionary<string, object> attachmentObject;
            if (!Json.TryParseObject(attachmentText, out attachmentObject))
            {
                return "attachment.json is not a valid JSON object.";
            }
            AttachmentInfo att = AttachmentInfo.FromJson(attachmentObject);

            if (!string.Equals(att.Identity, dirName, StringComparison.Ordinal))
            {
                return "attachment.identity does not match the session directory.";
            }
            if (string.IsNullOrEmpty(att.Token) || att.Token.Length > 512 || att.Token.Trim().Length == 0)
            {
                return "attachment.token is missing.";
            }
            if (string.IsNullOrEmpty(att.Version))
            {
                return "attachment.version is missing.";
            }
            if (string.IsNullOrEmpty(att.ProjectFilePath) || !PathUtil.IsRooted(att.ProjectFilePath))
            {
                return "attachment.projectFilePath is missing or not an absolute path.";
            }
            if (!PathUtil.SamePath(att.ProjectFilePath, req.ProjectFilePath))
            {
                return "attachment.projectFilePath does not match request.projectFilePath.";
            }
            if (string.IsNullOrEmpty(att.CodesysPath) || !PathUtil.IsRooted(att.CodesysPath))
            {
                return "attachment.codesysPath is missing or not an absolute path.";
            }
            if (!PathUtil.SamePath(att.CodesysPath, req.CodesysPath))
            {
                return "attachment.codesysPath does not match request.codesysPath.";
            }
            if (string.IsNullOrEmpty(att.WorkspaceDir) || !PathUtil.IsRooted(att.WorkspaceDir))
            {
                return "attachment.workspaceDir is missing or not an absolute path.";
            }
            if (string.IsNullOrEmpty(att.ProfileName))
            {
                return "attachment.profileName is missing.";
            }

            // 7. script: only the prepared script at the exact session path
            string expectedScript = Path.Combine(normalizedDir, FileNames.Script);
            if (!PathUtil.SamePath(req.ScriptPath, expectedScript))
            {
                return "Request scriptPath must be exactly " + expectedScript + "; arbitrary script paths are refused.";
            }
            if (!File.Exists(expectedScript))
            {
                return "attach-watcher.py is missing from the session directory.";
            }
            if (PathUtil.IsExistingReparsePoint(expectedScript))
            {
                return "attach-watcher.py must not be a symbolic link or reparse point.";
            }
            try
            {
                FileAttributes scriptAttributes = File.GetAttributes(expectedScript);
                if ((scriptAttributes & FileAttributes.Directory) != 0)
                {
                    return "attach-watcher.py is not a regular file.";
                }
            }
            catch (Exception)
            {
                return "attach-watcher.py could not be inspected.";
            }

            attachment = att;
            return null;
        }
    }
}
