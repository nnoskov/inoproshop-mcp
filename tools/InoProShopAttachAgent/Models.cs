using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace InoProShopAttachAgent
{
    /// <summary>Product identity and wire-protocol constants.</summary>
    internal static class AgentInfo
    {
        public const int Protocol = 1;
        public const string Version = "1.0.0";
        public const string ProductName = "InoProShopAttachAgent";
    }

    /// <summary>Result codes defined by the auto-attach protocol (protocol = 1).</summary>
    internal static class Codes
    {
        public const string Attached = "attached";
        public const string ElevationRequired = "elevation_required";
        public const string TargetNotFound = "target_not_found";
        public const string TargetAmbiguous = "target_ambiguous";
        public const string TargetBusy = "target_busy";
        public const string ForegroundFailed = "foreground_failed";
        public const string DialogNotFound = "dialog_not_found";
        public const string DialogSubmitFailed = "dialog_submit_failed";
        public const string ScriptFailed = "script_failed";
        public const string Timeout = "timeout";
        public const string InvalidRequest = "invalid_request";
        public const string NonInteractive = "non_interactive";
        public const string AgentError = "agent_error";
        public const string NoPendingRequest = "no_pending_request";
    }

    /// <summary>File names that make up the on-disk protocol.</summary>
    internal static class FileNames
    {
        public const string Request = "auto-attach.request.json";
        public const string Result = "auto-attach.result.json";
        public const string Claim = "auto-attach.claimed";
        public const string Attachment = "attachment.json";
        public const string Script = "attach-watcher.py";
        public const string Session = "session.json";
        public const string Ready = "ready.signal";
        public const string Terminate = "terminate.signal";
        public const string AutoAttachDir = "auto-attach";
        public const string Heartbeat = "agent.json";
        public const string Log = "agent.log";
    }

    /// <summary>Commands understood by the CLI.</summary>
    internal static class Commands
    {
        public const string Run = "run";
        public const string Handle = "handle";
        public const string Status = "status";
        public const string SelfTest = "self-test";
        public const string Help = "help";
    }

    /// <summary>Parsed command line.</summary>
    internal sealed class AgentOptions
    {
        public string Command = Commands.Run;
        public string SessionRoot = "";
        public string SessionDir = "";
        public int PollMs = 200;
        public int TimeoutMs = 30000;
        /// <summary>True when --timeout was given explicitly on the command line.</summary>
        public bool TimeoutSpecified;
        public bool Verbose;
    }

    /// <summary>Timing policy shared by the resident and one-shot modes.</summary>
    internal static class Timing
    {
        /// <summary>One-shot default when --timeout is omitted (handle).</summary>
        public const int DefaultHandleTimeoutMs = 30000;
        /// <summary>Resident safety cap when --timeout was not given explicitly to run.</summary>
        public const int ResidentMaxWaitMs = 600000;

        /// <summary>
        /// Ready-wait budget: request.deadline always bounds the wait. One-shot agents
        /// are additionally capped by --timeout (default 30 s). The resident agent is
        /// capped by --timeout only when the operator passed it explicitly; otherwise
        /// it follows the request deadline up to ResidentMaxWaitMs, so MCP timeouts
        /// larger than 30 s are not cut short by an agent default.
        /// </summary>
        public static long EffectiveWaitMs(AgentOptions options, bool isResident, long deadline, long now)
        {
            long byDeadline = Math.Max(0, deadline - now);
            if (isResident && !options.TimeoutSpecified)
            {
                return Math.Min((long)ResidentMaxWaitMs, byDeadline);
            }
            return Math.Min((long)options.TimeoutMs, byDeadline);
        }
    }

    /// <summary>auto-attach.request.json as written by the MCP server.</summary>
    internal sealed class AttachRequest
    {
        public long Protocol = -1;
        public string RequestId;
        public string SessionId;
        public string IpcDir;
        public string ProjectFilePath;
        public string CodesysPath;
        public string ProfileName;
        public string ScriptPath;
        public long CreatedAt;
        public long Deadline;
        public bool HasDeadline;

        /// <summary>Lenient field extraction; all semantic checks live in RequestValidator.</summary>
        public static AttachRequest FromJson(Dictionary<string, object> obj)
        {
            AttachRequest r = new AttachRequest();
            long n;
            if (obj == null) return r;
            if (Json.TryGetLong(obj, "protocol", out n)) r.Protocol = n;
            r.RequestId = Json.GetString(obj, "requestId");
            r.SessionId = Json.GetString(obj, "sessionId");
            r.IpcDir = Json.GetString(obj, "ipcDir");
            r.ProjectFilePath = Json.GetString(obj, "projectFilePath");
            r.CodesysPath = Json.GetString(obj, "codesysPath");
            r.ProfileName = Json.GetString(obj, "profileName");
            r.ScriptPath = Json.GetString(obj, "scriptPath");
            if (Json.TryGetLong(obj, "createdAt", out n)) r.CreatedAt = n;
            if (Json.TryGetLong(obj, "deadline", out n))
            {
                r.Deadline = n;
                r.HasDeadline = true;
            }
            return r;
        }
    }

    /// <summary>attachment.json prepared by the MCP server for one session.</summary>
    internal sealed class AttachmentInfo
    {
        public string Identity;
        public string Token;
        public string ProjectFilePath;
        public string Version;
        public string WorkspaceDir;
        public string CodesysPath;
        public string ProfileName;

        public static AttachmentInfo FromJson(Dictionary<string, object> obj)
        {
            AttachmentInfo a = new AttachmentInfo();
            if (obj == null) return a;
            a.Identity = Json.GetString(obj, "identity");
            a.Token = Json.GetString(obj, "token");
            a.ProjectFilePath = Json.GetString(obj, "projectFilePath");
            a.Version = Json.GetString(obj, "version");
            a.WorkspaceDir = Json.GetString(obj, "workspaceDir");
            a.CodesysPath = Json.GetString(obj, "codesysPath");
            a.ProfileName = Json.GetString(obj, "profileName");
            return a;
        }
    }

    /// <summary>auto-attach.result.json. Never carries the session token.</summary>
    internal sealed class AutoAttachResult
    {
        public int Protocol = AgentInfo.Protocol;
        public string RequestId = "";
        public string Status = "failed";
        public string Code = Codes.AgentError;
        public string Message = "";
        public int AgentPid;
        public int? TargetPid;
        public bool Elevated;
        public long StartedAt;
        public long FinishedAt;
        public int DurationMs;

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder(512);
            sb.Append("{\"protocol\":").Append(Protocol.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"requestId\":\"").Append(Json.Escape(RequestId)).Append('"');
            sb.Append(",\"status\":\"").Append(Json.Escape(Status)).Append('"');
            sb.Append(",\"code\":\"").Append(Json.Escape(Code)).Append('"');
            sb.Append(",\"message\":\"").Append(Json.Escape(Message)).Append('"');
            sb.Append(",\"agentPid\":").Append(AgentPid.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"targetPid\":");
            if (TargetPid.HasValue) sb.Append(TargetPid.Value.ToString(CultureInfo.InvariantCulture));
            else sb.Append("null");
            sb.Append(",\"elevated\":").Append(Elevated ? "true" : "false");
            sb.Append(",\"startedAt\":").Append(StartedAt.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"finishedAt\":").Append(FinishedAt.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"durationMs\":").Append(DurationMs.ToString(CultureInfo.InvariantCulture));
            sb.Append('}');
            return sb.ToString();
        }
    }

    /// <summary>Resident heartbeat written to &lt;sessionRoot&gt;\auto-attach\agent.json.</summary>
    internal sealed class ResidentHeartbeat
    {
        public int Protocol = AgentInfo.Protocol;
        public string Version = AgentInfo.Version;
        public int Pid;
        public long StartedAt;
        public long HeartbeatAt;
        public string SessionRoot = "";
        public bool Elevated;

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{\"protocol\":").Append(Protocol.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"version\":\"").Append(Json.Escape(Version)).Append('"');
            sb.Append(",\"pid\":").Append(Pid.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"startedAt\":").Append(StartedAt.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"heartbeatAt\":").Append(HeartbeatAt.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"sessionRoot\":\"").Append(Json.Escape(SessionRoot)).Append('"');
            sb.Append(",\"elevated\":").Append(Elevated ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }
    }

    /// <summary>Outcome of processing one session directory.</summary>
    internal enum ProcessResult
    {
        NoRequest,
        AlreadyClaimed,
        AlreadyComplete,
        ResultWritten,
        Fatal
    }

    /// <summary>Outcome of the UI automation phase.</summary>
    internal sealed class AutomationOutcome
    {
        public string Code = Codes.AgentError;
        public string Message = "";
        public int? TargetPid;

        public static AutomationOutcome Success(string message, int? targetPid)
        {
            AutomationOutcome o = new AutomationOutcome();
            o.Code = Codes.Attached;
            o.Message = message;
            o.TargetPid = targetPid;
            return o;
        }

        public static AutomationOutcome Fail(string code, string message, int? targetPid)
        {
            AutomationOutcome o = new AutomationOutcome();
            o.Code = string.IsNullOrEmpty(code) ? Codes.AgentError : code;
            o.Message = message ?? "";
            o.TargetPid = targetPid;
            return o;
        }
    }
}
