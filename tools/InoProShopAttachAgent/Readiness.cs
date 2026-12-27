using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace InoProShopAttachAgent
{
    internal sealed class ReadyEvaluation
    {
        public bool Ready;
        public int WatcherPid;
        public string Summary = "";
    }

    /// <summary>
    /// Watcher handshake validation. Mirrors the checks the MCP server performs when
    /// it attaches, so that "attached" means the MCP server will accept the session:
    /// session.json (attached, identity, version, token, live pid) and ready.signal
    /// (sessionToken, version, pid) must agree with attachment.json, and no
    /// terminate.signal may be present. Token values are compared, never printed.
    /// </summary>
    internal static class Readiness
    {
        public static ReadyEvaluation Evaluate(string sessionDir, string sessionId, AttachmentInfo attachment)
        {
            ReadyEvaluation eval = new ReadyEvaluation();
            if (attachment == null)
            {
                eval.Summary = "attachment metadata unavailable";
                return eval;
            }
            string sessionPath = Path.Combine(sessionDir, FileNames.Session);
            string readyPath = Path.Combine(sessionDir, FileNames.Ready);
            string terminatePath = Path.Combine(sessionDir, FileNames.Terminate);

            List<string> parts = new List<string>();
            bool sessionExists = File.Exists(sessionPath);
            bool readyExists = File.Exists(readyPath);
            bool terminateExists = File.Exists(terminatePath);
            bool tooLarge;
            string sessionText = sessionExists ? Storage.ReadTextLimited(sessionPath, 128 * 1024, out tooLarge) : null;
            string readyText = readyExists ? Storage.ReadTextLimited(readyPath, 128 * 1024, out tooLarge) : null;
            Dictionary<string, object> sessionObj = null;
            Dictionary<string, object> readyObj = null;
            bool sessionParsed = false;
            bool readyParsed = false;
            if (sessionText != null) sessionParsed = Json.TryParseObject(sessionText, out sessionObj);
            if (readyText != null) readyParsed = Json.TryParseObject(readyText, out readyObj);

            bool ready = sessionParsed && readyParsed && !terminateExists;
            int watcherPid = 0;

            if (!sessionExists)
            {
                parts.Add("session.json=missing");
            }
            else if (!sessionParsed)
            {
                parts.Add("session.json=invalid");
            }
            else
            {
                bool attached = Json.GetBool(sessionObj, "attached");
                string identity = Json.GetString(sessionObj, "identity");
                string version = Json.GetString(sessionObj, "version");
                string token = Json.GetString(sessionObj, "token");
                long pidValue;
                bool pidOk = Json.TryGetLong(sessionObj, "pid", out pidValue) && pidValue > 0 && pidValue <= int.MaxValue;
                long pid = pidOk ? pidValue : 0;
                bool alive = pidOk && ProcessUtil.IsAlive((int)pid);
                bool identityOk = identity != null && string.Equals(identity, sessionId, StringComparison.Ordinal);
                bool versionOk = version != null && string.Equals(version, attachment.Version, StringComparison.Ordinal);
                bool tokenOk = token != null && attachment.Token != null && string.Equals(token, attachment.Token, StringComparison.Ordinal);
                parts.Add("session.json[attached=" + (attached ? "true" : "false")
                    + ", identityMatch=" + (identityOk ? "true" : "false")
                    + ", versionMatch=" + (versionOk ? "true" : "false")
                    + ", tokenMatch=" + (tokenOk ? "true" : "false")
                    + ", pid=" + (pidOk ? pid.ToString() : "none")
                    + ", pidAlive=" + (alive ? "true" : "false") + "]");
                if (!(attached && identityOk && versionOk && tokenOk && pidOk && alive)) ready = false;
                if (pidOk) watcherPid = (int)pid;
            }

            if (!readyExists)
            {
                parts.Add("ready.signal=missing");
            }
            else if (!readyParsed)
            {
                parts.Add("ready.signal=invalid");
            }
            else
            {
                long pidValue;
                bool sessionPidOk;
                string readyToken = Json.GetString(readyObj, "sessionToken");
                string readyVersion = Json.GetString(readyObj, "version");
                bool readyTokenOk = readyToken != null && attachment.Token != null && string.Equals(readyToken, attachment.Token, StringComparison.Ordinal);
                bool readyVersionOk = readyVersion != null && string.Equals(readyVersion, attachment.Version, StringComparison.Ordinal);
                bool readyPidOk = false;
                if (Json.TryGetLong(readyObj, "pid", out pidValue) && pidValue > 0 && pidValue <= int.MaxValue)
                {
                    long sPid;
                    sessionPidOk = sessionParsed && Json.TryGetLong(sessionObj, "pid", out sPid) && sPid == pidValue;
                    readyPidOk = sessionPidOk;
                }
                if (!(readyTokenOk && readyVersionOk && readyPidOk)) ready = false;
                parts.Add("ready.signal[tokenMatch=" + (readyTokenOk ? "true" : "false")
                    + ", versionMatch=" + (readyVersionOk ? "true" : "false")
                    + ", pidMatch=" + (readyPidOk ? "true" : "false") + "]");
            }

            parts.Add("terminate.signal=" + (terminateExists ? "present" : "absent"));
            eval.Ready = ready;
            eval.WatcherPid = watcherPid;
            eval.Summary = string.Join("; ", parts.ToArray());
            return eval;
        }
    }
}
