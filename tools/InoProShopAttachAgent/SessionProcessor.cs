using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Processes one session directory: claims the request, validates it, runs the
    /// automation, writes auto-attach.result.json atomically, then removes the request
    /// and the claim. A terminal result is written for every claimed request - including
    /// invalid requests, non-interactive runs, target/elevation/dialog failures and
    /// timeouts - and never contains the session token.
    /// </summary>
    internal sealed class SessionProcessor
    {
        private const long MaxRequestBytes = 128 * 1024;
        private const int MaxRequestIdLength = 200;

        private readonly AgentOptions _options;
        private readonly string _sessionRoot;
        private readonly Logger _log;
        private readonly bool _isResident;
        private readonly int _agentPid;
        private readonly bool _elevated;

        public SessionProcessor(AgentOptions options, string sessionRoot, Logger log, bool isResident)
        {
            _options = options;
            _sessionRoot = sessionRoot;
            _log = log;
            _isResident = isResident;
            _agentPid = System.Diagnostics.Process.GetCurrentProcess().Id;
            _elevated = Integrity.IsSelfElevated();
        }

        /// <summary>Claims and handles the request in a session directory, if any.</summary>
        public ProcessResult Process(string sessionDir)
        {
            string requestPath = Path.Combine(sessionDir, FileNames.Request);
            string claimPath = Path.Combine(sessionDir, FileNames.Claim);
            string resultPath = Path.Combine(sessionDir, FileNames.Result);
            long startedAt = Clock.NowMs();

            if (!File.Exists(requestPath)) return ProcessResult.NoRequest;

            string text = null;
            bool tooLarge = false;
            bool readFailed = false;
            try
            {
                FileInfo info = new FileInfo(requestPath);
                if (!info.Exists) return ProcessResult.NoRequest;
                if (info.Length > MaxRequestBytes)
                {
                    tooLarge = true;
                }
                else
                {
                    text = Storage.ReadTextLimited(requestPath, MaxRequestBytes, out tooLarge);
                    if (text == null && !tooLarge) readFailed = true;
                }
            }
            catch (Exception)
            {
                readFailed = true;
            }

            string rawRequestId = "";
            AttachRequest req = null;
            string preError = null;
            if (tooLarge)
            {
                preError = "Request file is too large (" + MaxRequestBytes + " bytes max).";
            }
            else if (readFailed)
            {
                preError = "Request file could not be read (it may have been removed or locked).";
            }
            else
            {
                Dictionary<string, object> obj;
                if (!Json.TryParseObject(text, out obj))
                {
                    preError = "Request is not a valid JSON object.";
                }
                else
                {
                    req = AttachRequest.FromJson(obj);
                    rawRequestId = req.RequestId ?? "";
                }
            }
            if (rawRequestId.Length > MaxRequestIdLength) rawRequestId = rawRequestId.Substring(0, MaxRequestIdLength);

            // The MCP server may have removed the request between the reads above.
            if (!File.Exists(requestPath)) return ProcessResult.NoRequest;

            bool alreadyExists;
            bool claimed;
            try
            {
                claimed = Storage.TryCreateClaim(claimPath, rawRequestId.Length > 0 ? rawRequestId : "invalid", out alreadyExists);
            }
            catch (Exception ex)
            {
                _log.Error("Cannot create the claim file in session " + Path.GetFileName(sessionDir) + ": " + ex.GetType().Name + ": " + ex.Message);
                return ProcessResult.Fatal;
            }
            if (!claimed)
            {
                if (alreadyExists)
                {
                    _log.Debug("Session " + Path.GetFileName(sessionDir) + " is already claimed by another agent; skipping.");
                    return ProcessResult.AlreadyClaimed;
                }
                return ProcessResult.Fatal;
            }

            try
            {
                return RunClaimed(sessionDir, requestPath, resultPath, startedAt, rawRequestId, req, preError);
            }
            finally
            {
                Storage.TryDelete(claimPath);
            }
        }

        private ProcessResult RunClaimed(string sessionDir, string requestPath, string resultPath, long startedAt,
            string rawRequestId, AttachRequest req, string preError)
        {
            AutoAttachResult result = new AutoAttachResult();
            result.Protocol = AgentInfo.Protocol;
            result.RequestId = rawRequestId ?? "";
            result.AgentPid = _agentPid;
            result.Elevated = _elevated;
            result.StartedAt = startedAt;
            string token = "";
            try
            {
                if (!File.Exists(requestPath)) return ProcessResult.NoRequest;

                // Never handle the same request twice: a terminal result with this
                // requestId already exists (e.g. the previous run could not delete the
                // request). Remove the leftover request without any UI action.
                if (rawRequestId.Length > 0)
                {
                    string existing = Storage.ReadResultRequestId(resultPath);
                    if (existing != null && string.Equals(existing, rawRequestId, StringComparison.Ordinal))
                    {
                        _log.Info("Session " + req.SessionId + " already has a result for requestId=" + rawRequestId + "; removing the leftover request without UI action.");
                        Storage.TryDelete(requestPath);
                        return ProcessResult.AlreadyComplete;
                    }
                }

                if (preError != null)
                {
                    return Finish(result, requestPath, resultPath, Codes.InvalidRequest, preError, null, token);
                }

                AttachmentInfo attachment;
                long validationNow = Clock.NowMs();
                string validationError = RequestValidator.Validate(req, sessionDir, _sessionRoot, validationNow, out attachment);
                if (validationError != null)
                {
                    return Finish(result, requestPath, resultPath, Codes.InvalidRequest, validationError, null, token);
                }
                token = attachment.Token ?? "";

                // Effective wait budget: the request deadline always applies. One-shot
                // agents are capped by --timeout (default 30 s). The resident follows the
                // deadline (up to 10 min) unless --timeout was passed explicitly to run.
                long effectiveWait = Timing.EffectiveWaitMs(_options, _isResident, req.Deadline, validationNow);
                long readyDeadline = validationNow + effectiveWait;
                _log.Debug("Request " + req.RequestId + " validated for session " + req.SessionId
                    + "; wait budget=" + effectiveWait.ToString(CultureInfo.InvariantCulture) + " ms, deadline=" + Clock.Iso(req.Deadline)
                    + ", effectiveDeadline=" + Clock.Iso(readyDeadline));

                Automation automation = new Automation(_log);
                AutomationOutcome outcome = automation.Run(req, attachment, sessionDir, readyDeadline, effectiveWait, startedAt);
                return Finish(result, requestPath, resultPath, outcome.Code, outcome.Message, outcome.TargetPid, token);
            }
            catch (Exception ex)
            {
                string message = "Unexpected agent error: " + ex.GetType().Name + ": " + ex.Message;
                message = TextSanitizer.RedactToken(message, token);
                _log.Error(TextSanitizer.CleanMessage(message, token));
                return Finish(result, requestPath, resultPath, Codes.AgentError, message, null, token);
            }
        }

        /// <summary>Writes the terminal result atomically, then removes the request. Never throws.</summary>
        private ProcessResult Finish(AutoAttachResult result, string requestPath, string resultPath, string code,
            string message, int? targetPid, string token)
        {
            result.Code = string.IsNullOrEmpty(code) ? Codes.AgentError : code;
            result.Status = result.Code == Codes.Attached ? "attached" : "failed";
            result.Message = TextSanitizer.CleanMessage(message ?? "", token);
            result.TargetPid = targetPid;
            long finished = Clock.NowMs();
            result.FinishedAt = finished;
            long duration = Math.Max(0, finished - result.StartedAt);
            result.DurationMs = duration > int.MaxValue ? int.MaxValue : (int)duration;

            try
            {
                Storage.AtomicWriteAllText(resultPath, result.ToJson());
            }
            catch (Exception ex)
            {
                _log.Error("Could not write auto-attach.result.json in session " + Path.GetFileName(Path.GetDirectoryName(resultPath))
                    + ": " + ex.GetType().Name + ": " + ex.Message);
                return ProcessResult.Fatal;
            }

            bool removed = Storage.TryDelete(requestPath);
            if (!removed)
            {
                _log.Warn("Result was written but auto-attach.request.json could not be removed yet; the next pass will clean it up.");
            }

            string summary = "Auto-attach finished: session=" + Path.GetFileName(Path.GetDirectoryName(resultPath))
                + " requestId=" + result.RequestId + " status=" + result.Status + " code=" + result.Code
                + " targetPid=" + (targetPid.HasValue ? targetPid.Value.ToString(CultureInfo.InvariantCulture) : "none")
                + " elevated=" + (_elevated ? "true" : "false")
                + " durationMs=" + result.DurationMs.ToString(CultureInfo.InvariantCulture)
                + " message=" + result.Message;
            _log.Info(TextSanitizer.CleanMessage(summary, token));
            return ProcessResult.ResultWritten;
        }
    }

    /// <summary>Finds session directories directly under the root: 24 lowercase hex names, not reparse points.</summary>
    internal static class SessionScanner
    {
        public static List<string> Scan(string sessionRoot)
        {
            List<string> result = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(sessionRoot) || !Directory.Exists(sessionRoot)) return result;
                string[] directories = Directory.GetDirectories(sessionRoot);
                for (int i = 0; i < directories.Length; i++)
                {
                    string dir = directories[i];
                    string name = "";
                    try { name = Path.GetFileName(dir); } catch (Exception) { name = ""; }
                    if (!PathUtil.IsHex24(name)) continue;
                    if (PathUtil.IsExistingReparsePoint(dir)) continue;
                    result.Add(Path.GetFullPath(dir));
                }
            }
            catch (Exception)
            {
                // unreadable root behaves like an empty one; the next poll retries
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }
}
