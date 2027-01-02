using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Offline self-test. Never opens a window, never sends input, never touches
    /// InoProShop. Uses a private temp fixture under %TEMP% and removes it afterwards.
    /// </summary>
    internal static class SelfTest
    {
        private static int _passed;
        private static int _failed;

        private static void Check(string name, bool condition, string detail = null)
        {
            if (condition)
            {
                _passed++;
                Console.Out.WriteLine("PASS " + name);
            }
            else
            {
                _failed++;
                Console.Out.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " - " + detail));
            }
        }

        public static int Run()
        {
            _passed = 0;
            _failed = 0;
            Console.Out.WriteLine(AgentInfo.ProductName + " " + AgentInfo.Version + " self-test (offline; no GUI, no InoProShop interaction)");
            string suffix = Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string[] candidates = new string[]
            {
                Path.Combine(Path.GetTempPath(), "inoproshop-attach-agent-selftest-" + suffix),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".selftest-" + suffix),
                Path.Combine(Environment.CurrentDirectory, ".selftest-" + suffix)
            };
            string baseDir = null;
            string root = null;
            for (int i = 0; i < candidates.Length && baseDir == null; i++)
            {
                try
                {
                    string candidate = candidates[i];
                    Directory.CreateDirectory(Path.Combine(candidate, "sessions"));
                    baseDir = candidate;
                    root = Path.Combine(baseDir, "sessions");
                }
                catch (Exception)
                {
                    baseDir = null;
                }
            }
            if (baseDir == null)
            {
                Console.Out.WriteLine("FAIL self-test harness: no writable scratch directory (tried %TEMP%, the executable directory and the current directory)");
                return 1;
            }
            Console.Out.WriteLine("scratch directory: " + baseDir);
            try
            {
                TestJson(baseDir);
                TestPaths(root, baseDir);
                TestTitleMatching();
                TestTiming();
                TestResultSerialization();
                TestIntegrity();
                TestValidator(root, baseDir);
                TestReadiness(root, baseDir);
                TestProcessor(root, baseDir);
                TestStorage(baseDir);
            }
            catch (Exception ex)
            {
                Check("self-test harness completes without unexpected exception", false, ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
                }
                catch (Exception)
                {
                    // leftover temp fixture is harmless
                }
            }
            Console.Out.WriteLine("self-test: " + _passed.ToString(CultureInfo.InvariantCulture) + " passed, " + _failed.ToString(CultureInfo.InvariantCulture) + " failed");
            return _failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ JSON

        private static void TestJson(string scratchDir)
        {
            string tricky = "C:\\Users\\hhb\\Проекты\\测试\\\"quoted\"\\back\\slash\nnew line\ttab\r\nend";
            AutoAttachResult r = new AutoAttachResult();
            r.Protocol = 1;
            r.RequestId = "11111111-2222-4333-8444-555555555555";
            r.Status = "failed";
            r.Code = "timeout";
            r.Message = tricky;
            r.AgentPid = 4242;
            r.TargetPid = 987654;
            r.Elevated = true;
            r.StartedAt = 1767000000123L;
            r.FinishedAt = 1767000001123L;
            r.DurationMs = 1000;
            string json = r.ToJson();
            Check("result JSON contains no raw newlines/carriage returns", json.IndexOf('\n') < 0 && json.IndexOf('\r') < 0);
            Check("result JSON keeps non-ASCII as UTF-8 text", json.IndexOf("Проекты", StringComparison.Ordinal) >= 0 && json.IndexOf("测试", StringComparison.Ordinal) >= 0);
            Dictionary<string, object> obj;
            bool parsed = Json.TryParseObject(json, out obj);
            Check("result JSON parses", parsed);
            if (parsed)
            {
                Check("result JSON round-trips quotes, backslashes, control chars and non-ASCII", (Json.GetString(obj, "message") ?? "") == tricky);
                Check("result JSON round-trips requestId/status/code", Json.GetString(obj, "requestId") == r.RequestId && Json.GetString(obj, "status") == "failed" && Json.GetString(obj, "code") == "timeout");
                long n = 0;
                bool ok = Json.TryGetLong(obj, "targetPid", out n) && n == 987654;
                ok = ok && Json.TryGetLong(obj, "agentPid", out n) && n == 4242;
                ok = ok && Json.TryGetLong(obj, "durationMs", out n) && n == 1000;
                ok = ok && Json.TryGetLong(obj, "startedAt", out n) && n == 1767000000123L;
                ok = ok && Json.TryGetLong(obj, "finishedAt", out n) && n == 1767000001123L;
                Check("result JSON round-trips numeric fields", ok);
                Check("result JSON round-trips boolean elevated", Json.GetBool(obj, "elevated"));
            }

            AutoAttachResult r2 = new AutoAttachResult();
            r2.RequestId = r.RequestId;
            r2.Status = "attached";
            r2.Code = "attached";
            r2.Message = "ok";
            r2.AgentPid = 1;
            r2.TargetPid = null;
            r2.Elevated = false;
            r2.StartedAt = 1;
            r2.FinishedAt = 2;
            r2.DurationMs = 1;
            string json2 = r2.ToJson();
            Dictionary<string, object> o2;
            bool p2 = Json.TryParseObject(json2, out o2);
            Check("null targetPid serializes as JSON null", p2 && json2.IndexOf("\"targetPid\":null", StringComparison.Ordinal) >= 0);
            Check("null targetPid parses back as null", p2 && o2["targetPid"] == null);
            Check("result serialization has exactly the 11 protocol fields", p2 && o2.Count == 11
                && o2.ContainsKey("protocol") && o2.ContainsKey("requestId") && o2.ContainsKey("status") && o2.ContainsKey("code")
                && o2.ContainsKey("message") && o2.ContainsKey("agentPid") && o2.ContainsKey("targetPid") && o2.ContainsKey("elevated")
                && o2.ContainsKey("startedAt") && o2.ContainsKey("finishedAt") && o2.ContainsKey("durationMs"));

            ResidentHeartbeat hb = new ResidentHeartbeat();
            hb.Pid = 77;
            hb.StartedAt = 10;
            hb.HeartbeatAt = 20;
            hb.SessionRoot = "D:\\Temp\\Проекты\\测试\\inoproshop-mcp-v1";
            hb.Elevated = true;
            string hbJson = hb.ToJson();
            Dictionary<string, object> hbObj;
            bool hbParsed = Json.TryParseObject(hbJson, out hbObj);
            Check("heartbeat JSON round-trips (7 protocol fields, unicode root)", hbParsed && hbObj.Count == 7
                && Json.GetString(hbObj, "sessionRoot") == hb.SessionRoot && Json.GetBool(hbObj, "elevated")
                && Json.GetString(hbObj, "version") == AgentInfo.Version && Json.GetString(hbObj, "protocol") == null);
            long hbPid = -1;
            bool hbPidOk = hbParsed && Json.TryGetLong(hbObj, "pid", out hbPid) && hbPid == 77;
            Check("heartbeat pid is numeric 77", hbPidOk);

            string esc = Json.Escape("a\"b\\c\nd\u0001e\u2028f");
            Check("JSON escape handles quotes, backslash, newline, control and line separators", esc == "a\\\"b\\\\c\\nd\\u0001e\\u2028f", esc);

            string requestJson = "{\"protocol\":1,\"requestId\":\"11111111-2222-4333-8444-555555555555\","
                + "\"projectFilePath\":\"D:\\\\tmp\\\\\\u4e2d\\u6587 \\u043f\\u0440\\u043e\\u0435\\u043a\\u0442.project\",\"deadline\":1767000000000}";
            Dictionary<string, object> reqObj;
            bool reqParsed = Json.TryParseObject(requestJson, out reqObj);
            AttachRequest req = reqParsed ? AttachRequest.FromJson(reqObj) : null;
            Check("request JSON with \\u escapes and unicode path parses", reqParsed && req != null
                && req.ProjectFilePath == "D:\\tmp\\中文 проект.project" && req.Deadline == 1767000000000L && req.Protocol == 1);

            Dictionary<string, object> bad;
            Check("JSON parser rejects malformed input", !Json.TryParseObject("{not json", out bad) && !Json.TryParseObject("", out bad) && !Json.TryParseObject(null, out bad));
            Check("JSON parser rejects array/null/string roots", !Json.TryParseObject("[1,2]", out bad) && !Json.TryParseObject("null", out bad) && !Json.TryParseObject("\"text\"", out bad));

            Dictionary<string, object> typed;
            Json.TryParseObject("{\"n\":\"1\",\"f\":1.5,\"k\":2.0,\"b\":true}", out typed);
            long num = 0;
            Check("integer extraction rejects strings/fractions and accepts integral floats",
                typed != null && !Json.TryGetLong(typed, "n", out num) && !Json.TryGetLong(typed, "f", out num)
                && Json.TryGetLong(typed, "k", out num) && num == 2 && !Json.GetBool(typed, "n") && Json.GetBool(typed, "b"));

            // UTF-8 without BOM on disk
            string utf8Path = Path.Combine(scratchDir, "utf8-roundtrip.json");
            try
            {
                Storage.AtomicWriteAllText(utf8Path, "{\"path\":\"D:\\\\Проекты\\\\测试\"}");
                byte[] bytes = File.ReadAllBytes(utf8Path);
                bool noBom = bytes.Length > 3 && !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                bool tooLarge;
                string read = Storage.ReadTextLimited(utf8Path, 4096, out tooLarge);
                Dictionary<string, object> disk = null;
                bool diskParsed = false;
                if (read != null) diskParsed = Json.TryParseObject(read, out disk);
                Check("files are written as UTF-8 without BOM and read back with unicode intact",
                    noBom && diskParsed && Json.GetString(disk, "path") == "D:\\Проекты\\测试");
            }
            finally
            {
                try { File.Delete(utf8Path); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------------ paths

        private static void TestPaths(string root, string baseDir)
        {
            string p = Path.Combine(baseDir, "Work Space", "中文 проект.project");
            bool same = PathUtil.SamePath(p, p.ToUpperInvariant())
                && PathUtil.SamePath(p, p.Replace('\\', '/'))
                && PathUtil.SamePath(p, Path.Combine(baseDir, "Work Space", "sub", "..", "中文 проект.project") + "\\")
                && PathUtil.SamePath(p, "\"" + p + "\"");
            Check("SamePath accepts case, forward-slash, trailing-separator and dot-segment variants", same);
            Check("SamePath rejects different paths", !PathUtil.SamePath(p, Path.Combine(baseDir, "Work Space", "other.project")) && !PathUtil.SamePath(p, "") && !PathUtil.SamePath("", ""));
            Check("Normalize resolves relative/dot segments and trims trailing separators", PathUtil.Normalize(Path.Combine(baseDir, "a", "..", "b") + "\\") == PathUtil.Normalize(Path.Combine(baseDir, "b")));
            Check("IsRooted distinguishes absolute from relative", PathUtil.IsRooted(p) && !PathUtil.IsRooted("relative\\path"));

            string id = "0123456789abcdef01234567";
            Check("session id accepts 24 lowercase hex chars", PathUtil.IsHex24(id));
            Check("session id rejects uppercase, wrong length, non-hex and null",
                !PathUtil.IsHex24(id.ToUpperInvariant()) && !PathUtil.IsHex24(id.Substring(0, 23)) && !PathUtil.IsHex24(id + "0")
                && !PathUtil.IsHex24("0123456789abcdef0123456g") && !PathUtil.IsHex24(null) && !PathUtil.IsHex24(""));

            string dir = "";
            string err = "";
            Check("session dir accepts a direct 24-hex child of the root",
                PathUtil.IsValidSessionDir(root, Path.Combine(root, id), out dir, out err) && PathUtil.SamePath(dir, Path.Combine(root, id)), err);
            string escape = Path.Combine(root, "..", id);
            string nested = Path.Combine(root, id, "nested");
            string upper = Path.Combine(root, id.ToUpperInvariant());
            string shortName = Path.Combine(root, "short");
            Check("session dir rejects traversal outside the root", !PathUtil.IsValidSessionDir(root, escape, out dir, out err));
            Check("session dir rejects nested directories", !PathUtil.IsValidSessionDir(root, nested, out dir, out err));
            Check("session dir rejects uppercase hex names", !PathUtil.IsValidSessionDir(root, upper, out dir, out err));
            Check("session dir rejects short names and relative paths", !PathUtil.IsValidSessionDir(root, shortName, out dir, out err) && !PathUtil.IsValidSessionDir(root, "relative\\" + id, out dir, out err));
            Check("session dir rejects a different root", !PathUtil.IsValidSessionDir(Path.Combine(baseDir, "other-root"), Path.Combine(root, id), out dir, out err));

            string token = Guid.NewGuid().ToString();
            string raw = "boom token=" + token.ToUpperInvariant() + " and " + token + "\nsecond line\tend";
            string redacted = TextSanitizer.RedactToken(raw, token);
            Check("token redaction removes every case variant", !TextSanitizer.ContainsToken(redacted, token) && redacted.IndexOf("[redacted]", StringComparison.Ordinal) >= 0);
            string cleaned = TextSanitizer.CleanMessage(raw, token);
            Check("clean message is single-line, redacted and bounded", cleaned.IndexOf('\n') < 0 && cleaned.IndexOf('\t') < 0 && !TextSanitizer.ContainsToken(cleaned, token) && cleaned.Length <= 1800);
            Check("long messages are truncated", TextSanitizer.CleanMessage(new string('x', 5000), token).Length <= 1800);
            Check("empty/null token never breaks redaction", TextSanitizer.RedactToken("abc", null) == "abc" && TextSanitizer.RedactToken(null, token) == "");
        }

        private static void TestTitleMatching()
        {
            string proj = "D:\\Projects\\Demo\\demo-live-copy.project";
            Check("title full path match", TargetFinder.TitleMatchesProject("D:\\Projects\\Demo\\demo-live-copy.project - InoProShop(V1.10.0.3)", proj));
            Check("title file-name match with suffix and modified marker",
                TargetFinder.TitleMatchesProject("demo-live-copy.project - InoProShop(V1.10.0.3)", proj)
                && TargetFinder.TitleMatchesProject("demo-live-copy.project* - InoProShop(V1.10.0.3)", proj));
            Check("title match is case-insensitive", TargetFinder.TitleMatchesProject("d:\\projects\\demo\\DEMO-LIVE-COPY.PROJECT* - InoProShop(V1.10.0.3)", proj));
            Check("title rejects other projects including similar names",
                !TargetFinder.TitleMatchesProject("D:\\Projects\\Demo\\other.project - InoProShop(V1.10.0.3)", proj)
                && !TargetFinder.TitleMatchesProject("D:\\Projects\\Demo\\bar-demo-live-copy.project - InoProShop(V1.10.0.3)", proj)
                && !TargetFinder.TitleMatchesProject("D:\\Projects\\Demo\\demo-live-copy.project.~u - InoProShop(V1.10.0.3)", proj)
                && !TargetFinder.TitleMatchesProject("D:\\Projects\\Demo\\demo-live-copy.projectbackup - InoProShop(V1.10.0.3)", proj));
            Check("title rejects empty, dialog and bare-app titles",
                !TargetFinder.TitleMatchesProject("", proj) && !TargetFinder.TitleMatchesProject("Choose script file to open", proj)
                && !TargetFinder.TitleMatchesProject("InoProShop(V1.10.0.3)", proj));
            Check("empty app title matches configured profile (trim and case-insensitive)",
                TargetFinder.TitleIsEmptyApp("InoProShop(V1.10.0.3)", "InoProShop(V1.10.0.3)")
                && TargetFinder.TitleIsEmptyApp("InoProShop(V1.10.0.3) ", "InoProShop(V1.10.0.3)")
                && TargetFinder.TitleIsEmptyApp("inoproshop(v1.10.0.3)", "InoProShop(V1.10.0.3)"));
            Check("empty app title rejects project, dialog and other profile titles",
                !TargetFinder.TitleIsEmptyApp("", "InoProShop(V1.10.0.3)")
                && !TargetFinder.TitleIsEmptyApp("demo.project - InoProShop(V1.10.0.3)", "InoProShop(V1.10.0.3)")
                && !TargetFinder.TitleIsEmptyApp("InoProShop(V1.9.1.6)", "InoProShop(V1.10.0.3)")
                && !TargetFinder.TitleIsEmptyApp("Choose script file to open", "InoProShop(V1.10.0.3)"));
            string uni = "D:\\Projects\\测试\\中文 проект.project";
            Check("title matches unicode project paths",
                TargetFinder.TitleMatchesProject("D:\\Projects\\测试\\中文 проект.project - InoProShop(V1.10.0.3)", uni)
                && TargetFinder.TitleMatchesProject("\\中文 проект.project* - InoProShop(V1.10.0.3)", uni));
        }

        // ------------------------------------------------------------------ timing

        private static void TestTiming()
        {
            long now = 1000000L;
            AgentOptions handleDefault = new AgentOptions();
            Check("one-shot default wait is capped at 30 s by --timeout", Timing.EffectiveWaitMs(handleDefault, false, now + 100000, now) == 30000);
            AgentOptions handleLong = new AgentOptions();
            handleLong.TimeoutMs = 45000;
            handleLong.TimeoutSpecified = true;
            Check("one-shot explicit --timeout caps the wait", Timing.EffectiveWaitMs(handleLong, false, now + 100000, now) == 45000);
            Check("request deadline always bounds the wait",
                Timing.EffectiveWaitMs(handleDefault, false, now + 5000, now) == 5000
                && Timing.EffectiveWaitMs(handleDefault, true, now + 5000, now) == 5000);
            Check("resident without explicit --timeout follows the request deadline (up to 10 min)",
                Timing.EffectiveWaitMs(handleDefault, true, now + 120000, now) == 120000
                && Timing.EffectiveWaitMs(handleDefault, true, now + 900000, now) == Timing.ResidentMaxWaitMs);
            AgentOptions residentCapped = new AgentOptions();
            residentCapped.TimeoutMs = 30000;
            residentCapped.TimeoutSpecified = true;
            Check("resident explicit --timeout caps the wait", Timing.EffectiveWaitMs(residentCapped, true, now + 900000, now) == 30000);
            Check("expired deadline yields zero wait", Timing.EffectiveWaitMs(handleDefault, true, now - 1, now) == 0);
        }

        // ------------------------------------------------------------------ result

        private static void TestResultSerialization()
        {
            string token = Guid.NewGuid().ToString();
            AutoAttachResult r = new AutoAttachResult();
            r.RequestId = Guid.NewGuid().ToString();
            r.Code = Codes.ElevationRequired;
            r.Status = "failed";
            r.Message = TextSanitizer.CleanMessage("Run as administrator; token=" + token + " must not leak", token);
            r.AgentPid = Process.GetCurrentProcess().Id;
            r.TargetPid = 1234;
            r.Elevated = false;
            r.StartedAt = 100;
            r.FinishedAt = 250;
            r.DurationMs = 150;
            string json = r.ToJson();
            Dictionary<string, object> obj;
            bool parsed = Json.TryParseObject(json, out obj);
            Check("result serialization: failed status with protocol code", parsed && Json.GetString(obj, "status") == "failed" && Json.GetString(obj, "code") == "elevation_required" && Json.GetString(obj, "requestId") == r.RequestId);
            Check("result serialization: token is redacted from the message", parsed && !TextSanitizer.ContainsToken(json, token) && (Json.GetString(obj, "message") ?? "").IndexOf("[redacted]", StringComparison.Ordinal) >= 0);
            Check("result serialization: attached status is only produced for code attached", r.Status == "failed" && json.IndexOf("\"status\":\"attached\"", StringComparison.Ordinal) < 0);
            Check("result serialization keeps numeric fields as JSON numbers", json.IndexOf("\"agentPid\":" + r.AgentPid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) >= 0
                && json.IndexOf("\"targetPid\":1234", StringComparison.Ordinal) >= 0 && json.IndexOf("\"durationMs\":150", StringComparison.Ordinal) >= 0 && json.IndexOf("\"elevated\":false", StringComparison.Ordinal) >= 0);
            Check("result serialization starts with protocol 1", json.StartsWith("{\"protocol\":1,", StringComparison.Ordinal));
            string[] allowed = new string[] { Codes.Attached, Codes.ElevationRequired, Codes.TargetNotFound, Codes.TargetAmbiguous, Codes.TargetBusy, Codes.ForegroundFailed, Codes.DialogNotFound, Codes.DialogSubmitFailed, Codes.ScriptFailed, Codes.Timeout, Codes.InvalidRequest, Codes.NonInteractive, Codes.AgentError, Codes.NoPendingRequest };
            bool allDefined = Codes.Attached == "attached" && Codes.ElevationRequired == "elevation_required" && Codes.TargetNotFound == "target_not_found"
                && Codes.TargetAmbiguous == "target_ambiguous" && Codes.TargetBusy == "target_busy" && Codes.ForegroundFailed == "foreground_failed"
                && Codes.DialogNotFound == "dialog_not_found" && Codes.DialogSubmitFailed == "dialog_submit_failed" && Codes.ScriptFailed == "script_failed"
                && Codes.Timeout == "timeout" && Codes.InvalidRequest == "invalid_request" && Codes.NonInteractive == "non_interactive"
                && Codes.AgentError == "agent_error" && Codes.NoPendingRequest == "no_pending_request" && allowed.Length == 14;
            Check("all 14 protocol result codes have the exact specified spelling", allDefined);
        }

        private static void TestIntegrity()
        {
            int rid;
            bool ok = Integrity.TryGetSelfRid(out rid);
            Check("agent can read its own token integrity level", ok && rid >= 0, "rid=" + rid.ToString(CultureInfo.InvariantCulture));
            Check("integrity RID classification", Integrity.IsElevatedRid(0x3000) && Integrity.IsElevatedRid(0x4000) && !Integrity.IsElevatedRid(0x2000) && !Integrity.IsElevatedRid(0x1000)
                && Integrity.RidName(0x2000) == "Medium" && Integrity.RidName(0x3000) == "High" && Integrity.RidName(0x4000) == "System");
            Check("reading a non-existent process integrity fails cleanly", !Integrity.TryGetProcessRid(2147483646, out rid));
        }

        // ------------------------------------------------------------------ fixtures

        private sealed class Fixture
        {
            public string Root = "";
            public string Dir = "";
            public string Id = "";
            public string Workspace = "";
            public string ProjectPath = "";
            public string CodesysPath = "";
            public string ProfileName = "";
            public string Token = "";
            public string Version = "";
            public string ScriptPath = "";
            public Dictionary<string, object> Request = new Dictionary<string, object>();
            public Dictionary<string, object> Attachment = new Dictionary<string, object>();

            public void WriteRequest()
            {
                Storage.AtomicWriteAllText(Path.Combine(Dir, FileNames.Request), SelfTest.SerializeObject(Request));
            }

            public void WriteAttachment()
            {
                Storage.AtomicWriteAllText(Path.Combine(Dir, FileNames.Attachment), SelfTest.SerializeObject(Attachment));
            }

            public AttachRequest LoadRequest()
            {
                bool tooLarge;
                string text = Storage.ReadTextLimited(Path.Combine(Dir, FileNames.Request), 128 * 1024, out tooLarge);
                Dictionary<string, object> obj;
                if (text == null || !Json.TryParseObject(text, out obj)) return null;
                return AttachRequest.FromJson(obj);
            }
        }

        private static string SerializeObject(Dictionary<string, object> obj)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 2 * 1024 * 1024;
            return serializer.Serialize(obj);
        }

        private static Dictionary<string, object> Clone(Dictionary<string, object> source)
        {
            return new Dictionary<string, object>(source);
        }

        private static Fixture CreateFixture(string root, string baseDir, int index)
        {
            Fixture f = new Fixture();
            f.Root = root;
            // Always contains hex letters so case rules can be exercised (24 lowercase hex chars).
            f.Id = "ab" + (index + 1).ToString("x22", CultureInfo.InvariantCulture);
            f.Dir = Path.Combine(root, f.Id);
            Directory.CreateDirectory(f.Dir);
            f.Workspace = Path.Combine(baseDir, "ws-" + index.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(f.Workspace);
            f.ProjectPath = Path.Combine(f.Workspace, "中文 проект.project");
            File.WriteAllText(f.ProjectPath, "unchanged", Storage.Utf8NoBom);
            f.CodesysPath = Path.Combine(baseDir, "fake-install", "InoProShop.exe");
            f.ProfileName = "InoProShop(V1.10.0.3)";
            f.Token = Guid.NewGuid().ToString();
            f.Version = "1.1.1";
            f.ScriptPath = Path.Combine(f.Dir, FileNames.Script);
            File.WriteAllText(f.ScriptPath, "# prepared attach helper; never executed by the agent self-test\r\n", Storage.Utf8NoBom);

            f.Attachment = new Dictionary<string, object>();
            f.Attachment["identity"] = f.Id;
            f.Attachment["token"] = f.Token;
            f.Attachment["projectFilePath"] = f.ProjectPath;
            f.Attachment["version"] = f.Version;
            f.Attachment["workspaceDir"] = f.Workspace;
            f.Attachment["codesysPath"] = f.CodesysPath;
            f.Attachment["profileName"] = f.ProfileName;

            long now = Clock.NowMs();
            f.Request = new Dictionary<string, object>();
            f.Request["protocol"] = 1;
            f.Request["requestId"] = Guid.NewGuid().ToString();
            f.Request["sessionId"] = f.Id;
            f.Request["ipcDir"] = f.Dir;
            f.Request["projectFilePath"] = f.ProjectPath;
            f.Request["codesysPath"] = f.CodesysPath;
            f.Request["profileName"] = f.ProfileName;
            f.Request["scriptPath"] = f.ScriptPath;
            f.Request["createdAt"] = now;
            f.Request["deadline"] = now + 60000;

            f.WriteAttachment();
            f.WriteRequest();
            return f;
        }

        // ------------------------------------------------------------------ validation

        private static void Reject(string root, string baseDir, int index, string name, Action<Fixture> mutateRequest,
            Action<Fixture> mutateAttachment, Action<Fixture> postWrite, string expectedFragment)
        {
            Fixture f = CreateFixture(root, baseDir, index);
            try
            {
                if (mutateRequest != null) mutateRequest(f);
                f.WriteRequest();
                if (mutateAttachment != null) mutateAttachment(f);
                f.WriteAttachment();
                if (postWrite != null) postWrite(f);
                AttachRequest req = f.LoadRequest();
                AttachmentInfo att;
                string err = RequestValidator.Validate(req, f.Dir, root, Clock.NowMs(), out att);
                bool ok = err != null && att == null && (expectedFragment == null || err.IndexOf(expectedFragment, StringComparison.OrdinalIgnoreCase) >= 0);
                Check("validator rejects " + name, ok, "got: " + (err ?? "accepted"));
                if (err != null) Check("validation message for " + name + " carries no token", !TextSanitizer.ContainsToken(err, f.Token));
            }
            catch (Exception ex)
            {
                Check("validator rejects " + name, false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void TestValidator(string root, string baseDir)
        {
            int index = 0;
            Fixture ok = CreateFixture(root, baseDir, ++index);
            AttachmentInfo att;
            string err = RequestValidator.Validate(ok.LoadRequest(), ok.Dir, root, Clock.NowMs(), out att);
            Check("valid prepared session is accepted", err == null && att != null && att.Token == ok.Token && att.Version == ok.Version, err ?? "");

            // Case-insensitive / slash / dot-segment / trailing-separator tolerance.
            Fixture ci = CreateFixture(root, baseDir, ++index);
            Dictionary<string, object> r = Clone(ci.Request);
            r["ipcDir"] = ci.Dir.ToUpperInvariant() + "\\";
            r["projectFilePath"] = ci.ProjectPath.ToUpperInvariant();
            r["codesysPath"] = ci.CodesysPath.ToLowerInvariant();
            r["scriptPath"] = Path.Combine(ci.Dir.ToUpperInvariant(), "sub", "..", "attach-watcher.py");
            ci.Request = r;
            ci.WriteRequest();
            err = RequestValidator.Validate(ci.LoadRequest(), ci.Dir, root, Clock.NowMs(), out att);
            Check("paths are normalized and compared case-insensitively for request and attachment", err == null, err ?? "");

            // Attachment paths in a different case from the request must still match.
            Fixture ci2 = CreateFixture(root, baseDir, ++index);
            Dictionary<string, object> a2 = Clone(ci2.Attachment);
            a2["projectFilePath"] = ci2.ProjectPath.ToUpperInvariant();
            a2["codesysPath"] = ci2.CodesysPath.ToUpperInvariant();
            ci2.Attachment = a2;
            ci2.WriteAttachment();
            Dictionary<string, object> r2 = Clone(ci2.Request);
            r2["projectFilePath"] = ci2.ProjectPath.ToLowerInvariant();
            r2["codesysPath"] = ci2.CodesysPath.ToLowerInvariant();
            ci2.Request = r2;
            ci2.WriteRequest();
            err = RequestValidator.Validate(ci2.LoadRequest(), ci2.Dir, root, Clock.NowMs(), out att);
            Check("request/attachment path equality is case-insensitive", err == null, err ?? "");

            index = 100;
            Reject(root, baseDir, ++index, "protocol != 1", delegate(Fixture f) { f.Request["protocol"] = 2; }, null, null, "protocol");
            Reject(root, baseDir, ++index, "protocol as a string", delegate(Fixture f) { f.Request["protocol"] = "1"; }, null, null, "protocol");
            Reject(root, baseDir, ++index, "missing protocol", delegate(Fixture f) { f.Request.Remove("protocol"); }, null, null, "protocol");
            Reject(root, baseDir, ++index, "non-GUID requestId", delegate(Fixture f) { f.Request["requestId"] = "not-a-guid"; }, null, null, "requestId");
            Reject(root, baseDir, ++index, "missing requestId", delegate(Fixture f) { f.Request.Remove("requestId"); }, null, null, "requestId");
            Reject(root, baseDir, ++index, "numeric requestId", delegate(Fixture f) { f.Request["requestId"] = 12345; }, null, null, "requestId");
            Reject(root, baseDir, ++index, "expired deadline", delegate(Fixture f) { f.Request["deadline"] = Clock.NowMs() - 1000; }, null, null, "expired");
            Reject(root, baseDir, ++index, "missing deadline", delegate(Fixture f) { f.Request.Remove("deadline"); }, null, null, "deadline");
            Reject(root, baseDir, ++index, "string deadline", delegate(Fixture f) { f.Request["deadline"] = "9999999999999"; }, null, null, "deadline");
            Reject(root, baseDir, ++index, "sessionId different from the session directory", delegate(Fixture f) { f.Request["sessionId"] = "aaaaaaaaaaaaaaaaaaaaaaaa"; }, null, null, "sessionId");
            Reject(root, baseDir, ++index, "uppercase sessionId", delegate(Fixture f) { f.Request["sessionId"] = f.Id.ToUpperInvariant(); }, null, null, "sessionId");
            Reject(root, baseDir, ++index, "ipcDir pointing elsewhere", delegate(Fixture f) { f.Request["ipcDir"] = Path.Combine(f.Root, "aaaaaaaaaaaaaaaaaaaaaaaa"); }, null, null, "ipcDir");
            Reject(root, baseDir, ++index, "ipcDir traversal", delegate(Fixture f) { f.Request["ipcDir"] = Path.Combine(f.Dir, "..", "other"); }, null, null, "ipcDir");
            Reject(root, baseDir, ++index, "projectFilePath mismatch", delegate(Fixture f) { f.Request["projectFilePath"] = Path.Combine(f.Workspace, "other.project"); }, null, null, "projectFilePath");
            Reject(root, baseDir, ++index, "relative projectFilePath", delegate(Fixture f) { f.Request["projectFilePath"] = "relative\\project.project"; }, null, null, "projectFilePath");
            Reject(root, baseDir, ++index, "codesysPath mismatch", delegate(Fixture f) { f.Request["codesysPath"] = Path.Combine(f.Root, "Other", "InoProShop.exe"); }, null, null, "codesysPath");
            Reject(root, baseDir, ++index, "missing request profileName", delegate(Fixture f) { f.Request.Remove("profileName"); }, null, null, "profileName");

            Reject(root, baseDir, ++index, "scriptPath outside the session directory", delegate(Fixture f) { f.Request["scriptPath"] = Path.Combine(f.Workspace, "evil.py"); }, null, null, "scriptPath");
            Reject(root, baseDir, ++index, "scriptPath with another file name", delegate(Fixture f) { f.Request["scriptPath"] = Path.Combine(f.Dir, "other-script.py"); }, null, null, "scriptPath");
            Reject(root, baseDir, ++index, "relative scriptPath", delegate(Fixture f) { f.Request["scriptPath"] = "attach-watcher.py"; }, null, null, "scriptPath");
            Reject(root, baseDir, ++index, "scriptPath traversal escaping the session directory", delegate(Fixture f) { f.Request["scriptPath"] = Path.Combine(f.Dir, "nested", "..", "..", "attach-watcher.py"); }, null, null, "scriptPath");
            Reject(root, baseDir, ++index, "missing attach-watcher.py", null, null, delegate(Fixture f) { File.Delete(f.ScriptPath); }, "attach-watcher.py");

            Reject(root, baseDir, ++index, "missing attachment.json", null, null, delegate(Fixture f) { File.Delete(Path.Combine(f.Dir, FileNames.Attachment)); }, "attachment.json");
            Reject(root, baseDir, ++index, "malformed attachment.json", null, null, delegate(Fixture f)
            {
                Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Attachment), "{broken " + f.Token);
            }, "attachment.json");
            Reject(root, baseDir, ++index, "attachment identity mismatch", null, delegate(Fixture f) { f.Attachment["identity"] = "bbbbbbbbbbbbbbbbbbbbbbbb"; }, null, "identity");
            Reject(root, baseDir, ++index, "empty attachment token", null, delegate(Fixture f) { f.Attachment["token"] = ""; }, null, "token");
            Reject(root, baseDir, ++index, "missing attachment token", null, delegate(Fixture f) { f.Attachment.Remove("token"); }, null, "token");
            Reject(root, baseDir, ++index, "missing attachment version", null, delegate(Fixture f) { f.Attachment.Remove("version"); }, null, "version");
            Reject(root, baseDir, ++index, "attachment projectFilePath mismatch", null, delegate(Fixture f) { f.Attachment["projectFilePath"] = Path.Combine(f.Workspace, "other.project"); }, null, "projectFilePath");
            Reject(root, baseDir, ++index, "attachment codesysPath mismatch", null, delegate(Fixture f) { f.Attachment["codesysPath"] = Path.Combine(f.Root, "Other", "InoProShop.exe"); }, null, "codesysPath");
            Reject(root, baseDir, ++index, "missing attachment workspaceDir", null, delegate(Fixture f) { f.Attachment.Remove("workspaceDir"); }, null, "workspaceDir");
            Reject(root, baseDir, ++index, "relative attachment workspaceDir", null, delegate(Fixture f) { f.Attachment["workspaceDir"] = "relative\\ws"; }, null, "workspaceDir");
            Reject(root, baseDir, ++index, "missing attachment profileName", null, delegate(Fixture f) { f.Attachment.Remove("profileName"); }, null, "profileName");

            Reject(root, baseDir, ++index, "malformed request JSON", null, null, delegate(Fixture f)
            {
                Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Request), "{broken");
            }, "JSON object");
            Reject(root, baseDir, ++index, "non-object request JSON", null, null, delegate(Fixture f)
            {
                Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Request), "[1,2,3]");
            }, "JSON object");
        }

        // ------------------------------------------------------------------ readiness

        private static void WriteHandshake(Fixture f, Dictionary<string, object> session, Dictionary<string, object> ready)
        {
            Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Session), SerializeObject(session));
            Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Ready), SerializeObject(ready));
        }

        private static void TestReadiness(string root, string baseDir)
        {
            Fixture f = CreateFixture(root, baseDir, 500);
            int selfPid = Process.GetCurrentProcess().Id;
            long now = Clock.NowMs();
            Dictionary<string, object> attObj;
            bool attParsed = Json.TryParseObject(Storage.ReadTextLimited(Path.Combine(f.Dir, FileNames.Attachment), 65536, out tooLargeDummy), out attObj);
            AttachmentInfo att = attParsed ? AttachmentInfo.FromJson(attObj) : null;
            Check("readiness fixture attachment parses", att != null);

            Dictionary<string, object> session = new Dictionary<string, object>();
            session["pid"] = selfPid;
            session["token"] = f.Token;
            session["identity"] = f.Id;
            session["version"] = f.Version;
            session["startedAt"] = now;
            session["attached"] = true;
            Dictionary<string, object> ready = new Dictionary<string, object>();
            ready["version"] = f.Version;
            ready["sessionToken"] = f.Token;
            ready["pid"] = selfPid;
            ready["timestamp"] = now;

            WriteHandshake(f, session, ready);
            ReadyEvaluation ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness accepts a complete valid handshake (session.json + ready.signal)", ev.Ready && ev.WatcherPid == selfPid, ev.Summary);
            Check("readiness summary carries no token", !TextSanitizer.ContainsToken(ev.Summary, f.Token));

            // Missing ready.signal
            WriteHandshake(f, session, ready);
            File.Delete(Path.Combine(f.Dir, FileNames.Ready));
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a missing ready.signal", !ev.Ready && ev.Summary.IndexOf("ready.signal=missing", StringComparison.Ordinal) >= 0, ev.Summary);

            // Missing session.json
            WriteHandshake(f, session, ready);
            File.Delete(Path.Combine(f.Dir, FileNames.Session));
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a missing session.json", !ev.Ready && ev.Summary.IndexOf("session.json=missing", StringComparison.Ordinal) >= 0, ev.Summary);

            // Wrong token in session.json
            Dictionary<string, object> badSession = Clone(session);
            badSession["token"] = Guid.NewGuid().ToString();
            WriteHandshake(f, badSession, ready);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a session.json token mismatch", !ev.Ready && ev.Summary.IndexOf("tokenMatch=false", StringComparison.Ordinal) >= 0 && !TextSanitizer.ContainsToken(ev.Summary, f.Token), ev.Summary);

            // Wrong token in ready.signal
            Dictionary<string, object> badReady = Clone(ready);
            badReady["sessionToken"] = Guid.NewGuid().ToString();
            WriteHandshake(f, session, badReady);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a ready.signal token mismatch", !ev.Ready, ev.Summary);

            // Version mismatch
            badReady = Clone(ready);
            badReady["version"] = "9.9.9";
            WriteHandshake(f, session, badReady);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a ready.signal version mismatch", !ev.Ready, ev.Summary);
            Dictionary<string, object> badSessionVersion = Clone(session);
            badSessionVersion["version"] = "0.0.1";
            WriteHandshake(f, badSessionVersion, ready);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a session.json version mismatch", !ev.Ready, ev.Summary);

            // attached=false
            Dictionary<string, object> detached = Clone(session);
            detached["attached"] = false;
            WriteHandshake(f, detached, ready);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects attached=false", !ev.Ready, ev.Summary);

            // identity mismatch
            Dictionary<string, object> otherIdentity = Clone(session);
            otherIdentity["identity"] = "cccccccccccccccccccccccc";
            WriteHandshake(f, otherIdentity, ready);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a session.json identity mismatch", !ev.Ready, ev.Summary);

            // ready.pid mismatch
            Dictionary<string, object> wrongPid = Clone(ready);
            wrongPid["pid"] = selfPid + 1;
            WriteHandshake(f, session, wrongPid);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a ready.signal pid mismatch", !ev.Ready, ev.Summary);

            // dead watcher pid
            int deadPid = 0;
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false }))
                {
                    deadPid = p.Id;
                    p.WaitForExit(5000);
                }
            }
            catch (Exception)
            {
                deadPid = 2147483646;
            }
            Dictionary<string, object> deadSession = Clone(session);
            deadSession["pid"] = deadPid;
            Dictionary<string, object> deadReady = Clone(ready);
            deadReady["pid"] = deadPid;
            WriteHandshake(f, deadSession, deadReady);
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a dead watcher pid", !ev.Ready && ev.Summary.IndexOf("pidAlive=false", StringComparison.Ordinal) >= 0, ev.Summary);

            // terminate.signal present
            WriteHandshake(f, session, ready);
            Storage.AtomicWriteAllText(Path.Combine(f.Dir, FileNames.Terminate), "{\"timestamp\":1}");
            ev = Readiness.Evaluate(f.Dir, f.Id, att);
            Check("readiness rejects a terminated watcher (terminate.signal present)", !ev.Ready && ev.Summary.IndexOf("terminate.signal=present", StringComparison.Ordinal) >= 0, ev.Summary);
            File.Delete(Path.Combine(f.Dir, FileNames.Terminate));

            // Token never appears in a summary with mismatches; attachment on disk untouched.
            Check("readiness fixture project file is unchanged", File.ReadAllText(f.ProjectPath) == "unchanged");
        }

        private static bool tooLargeDummy;

        // ------------------------------------------------------------------ processor (no GUI)

        private static Dictionary<string, object> ReadJsonFile(string path)
        {
            bool tooLarge;
            string text = Storage.ReadTextLimited(path, 256 * 1024, out tooLarge);
            Dictionary<string, object> obj;
            if (text == null || !Json.TryParseObject(text, out obj)) return null;
            return obj;
        }

        private static void TestProcessor(string root, string baseDir)
        {
            AgentOptions opt = new AgentOptions();
            opt.SessionRoot = root;
            opt.TimeoutMs = 4000;
            opt.TimeoutSpecified = false;
            opt.PollMs = 50;
            Logger log = new Logger(root, false, false);
            SessionProcessor proc = new SessionProcessor(opt, root, log, false);
            int selfPid = Process.GetCurrentProcess().Id;
            string heartbeatPath = Path.Combine(root, FileNames.AutoAttachDir, FileNames.Heartbeat);
            if (File.Exists(heartbeatPath)) File.Delete(heartbeatPath);
            int index = 1000;

            // 1. No request file at all.
            Fixture none = CreateFixture(root, baseDir, ++index);
            File.Delete(Path.Combine(none.Dir, FileNames.Request));
            ProcessResult pr = proc.Process(none.Dir);
            Check("processor returns NoRequest without writing a result when no request exists",
                pr == ProcessResult.NoRequest && !File.Exists(Path.Combine(none.Dir, FileNames.Result)) && !File.Exists(Path.Combine(none.Dir, FileNames.Claim)));

            // 2. Invalid request, end-to-end without any UI interaction.
            Fixture inv = CreateFixture(root, baseDir, ++index);
            inv.Request["protocol"] = 7;
            inv.WriteRequest();
            pr = proc.Process(inv.Dir);
            string resultPath = Path.Combine(inv.Dir, FileNames.Result);
            Dictionary<string, object> res = File.Exists(resultPath) ? ReadJsonFile(resultPath) : null;
            bool invOk = pr == ProcessResult.ResultWritten && res != null
                && !File.Exists(Path.Combine(inv.Dir, FileNames.Request)) && !File.Exists(Path.Combine(inv.Dir, FileNames.Claim))
                && Json.GetString(res, "requestId") == (string)inv.Request["requestId"]
                && Json.GetString(res, "status") == "failed" && Json.GetString(res, "code") == "invalid_request"
                && (Json.GetString(res, "message") ?? "").IndexOf("protocol", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("invalid request: result invalid_request written, request and claim removed, no GUI action", invOk);
            long n = 0;
            bool fieldsOk = res != null && Json.TryGetLong(res, "protocol", out n) && n == 1
                && Json.TryGetLong(res, "agentPid", out n) && n == selfPid
                && res.ContainsKey("targetPid") && res["targetPid"] == null
                && res.ContainsKey("elevated") && (res["elevated"] is bool)
                && Json.TryGetLong(res, "startedAt", out n) && n > 0
                && Json.TryGetLong(res, "finishedAt", out n) && n > 0
                && Json.TryGetLong(res, "durationMs", out n) && n >= 0
                && res.Count == 11;
            Check("invalid request: result has all 11 fields with correct protocol types", fieldsOk);
            string rawResult = res != null ? Storage.ReadTextLimited(resultPath, 65536, out tooLargeDummy) : null;
            Check("invalid request: result does not leak the session token", rawResult != null && !TextSanitizer.ContainsToken(rawResult, inv.Token));
            Check("handle mode never writes a resident heartbeat", !File.Exists(heartbeatPath));

            // 3. Expired request.
            Fixture exp = CreateFixture(root, baseDir, ++index);
            exp.Request["deadline"] = Clock.NowMs() - 5000;
            exp.WriteRequest();
            pr = proc.Process(exp.Dir);
            res = ReadJsonFile(Path.Combine(exp.Dir, FileNames.Result));
            Check("expired request: invalid_request (request expired), request removed",
                pr == ProcessResult.ResultWritten && res != null && Json.GetString(res, "code") == "invalid_request"
                && (Json.GetString(res, "message") ?? "").IndexOf("expired", StringComparison.OrdinalIgnoreCase) >= 0
                && !File.Exists(Path.Combine(exp.Dir, FileNames.Request)));

            // 4. Malformed request JSON still gets a result (requestId is empty and cannot match).
            Fixture mal = CreateFixture(root, baseDir, ++index);
            Storage.AtomicWriteAllText(Path.Combine(mal.Dir, FileNames.Request), "{this is not json");
            pr = proc.Process(mal.Dir);
            res = ReadJsonFile(Path.Combine(mal.Dir, FileNames.Result));
            Check("malformed request JSON: invalid_request result written and request removed",
                pr == ProcessResult.ResultWritten && res != null && Json.GetString(res, "code") == "invalid_request"
                && Json.GetString(res, "requestId") == "" && !File.Exists(Path.Combine(mal.Dir, FileNames.Request)) && !File.Exists(Path.Combine(mal.Dir, FileNames.Claim)));

            // 5. Claim already exists: skip, write nothing, leave the claim and request untouched.
            Fixture claimed = CreateFixture(root, baseDir, ++index);
            string claimPath = Path.Combine(claimed.Dir, FileNames.Claim);
            File.WriteAllText(claimPath, "another-agent", Storage.Utf8NoBom);
            string requestBefore = File.ReadAllText(Path.Combine(claimed.Dir, FileNames.Request));
            pr = proc.Process(claimed.Dir);
            Check("existing claim: request is skipped, no result written, claim and request untouched",
                pr == ProcessResult.AlreadyClaimed && !File.Exists(Path.Combine(claimed.Dir, FileNames.Result))
                && File.Exists(claimPath) && File.ReadAllText(Path.Combine(claimed.Dir, FileNames.Request)) == requestBefore);
            File.Delete(claimPath);

            // 6. Existing terminal result for the same requestId: remove leftover request, never re-run.
            Fixture existing = CreateFixture(root, baseDir, ++index);
            Storage.AtomicWriteAllText(Path.Combine(existing.Dir, FileNames.Result), SerializeObject(new Dictionary<string, object>
            {
                { "protocol", 1 },
                { "requestId", existing.Request["requestId"] },
                { "status", "attached" },
                { "code", "attached" },
                { "message", "already done" }
            }));
            string resultBefore = File.ReadAllText(Path.Combine(existing.Dir, FileNames.Result));
            pr = proc.Process(existing.Dir);
            Check("existing result for the same requestId: leftover request removed without UI action or result overwrite",
                pr == ProcessResult.AlreadyComplete && !File.Exists(Path.Combine(existing.Dir, FileNames.Request))
                && !File.Exists(Path.Combine(existing.Dir, FileNames.Claim))
                && File.ReadAllText(Path.Combine(existing.Dir, FileNames.Result)) == resultBefore);

            // 7. Stale result for a different requestId is replaced.
            Fixture stale = CreateFixture(root, baseDir, ++index);
            stale.Request["protocol"] = 7;
            stale.WriteRequest();
            Storage.AtomicWriteAllText(Path.Combine(stale.Dir, FileNames.Result), SerializeObject(new Dictionary<string, object>
            {
                { "protocol", 1 },
                { "requestId", Guid.NewGuid().ToString() },
                { "status", "failed" },
                { "code", "timeout" },
                { "message", "old request" }
            }));
            pr = proc.Process(stale.Dir);
            res = ReadJsonFile(Path.Combine(stale.Dir, FileNames.Result));
            Check("stale result with a different requestId is replaced by the new result",
                pr == ProcessResult.ResultWritten && res != null && Json.GetString(res, "requestId") == (string)stale.Request["requestId"]
                && Json.GetString(res, "code") == "invalid_request");

            // 8. Valid request with no matching IDE window: automation runs only discovery and fails cleanly.
            Fixture valid = CreateFixture(root, baseDir, ++index);
            DateTime before = DateTime.UtcNow;
            pr = proc.Process(valid.Dir);
            DateTime after = DateTime.UtcNow;
            res = ReadJsonFile(Path.Combine(valid.Dir, FileNames.Result));
            string code = res != null ? Json.GetString(res, "code") : null;
            string expectedCode = Environment.UserInteractive ? "target_not_found" : "non_interactive";
            bool validOk = pr == ProcessResult.ResultWritten && res != null && code == expectedCode
                && Json.GetString(res, "status") == "failed" && res["targetPid"] == null
                && !File.Exists(Path.Combine(valid.Dir, FileNames.Request)) && !File.Exists(Path.Combine(valid.Dir, FileNames.Claim));
            Check("valid request with no matching IDE window fails cleanly (" + expectedCode + ") and cleans up", validOk, "got code=" + (code ?? "null") + " message=" + (res != null ? Json.GetString(res, "message") : "no result"));
            Check("target discovery failure is quick (no timeout wait)", (after - before).TotalSeconds < 4.0, (after - before).TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s");
            rawResult = res != null ? Storage.ReadTextLimited(Path.Combine(valid.Dir, FileNames.Result), 65536, out tooLargeDummy) : null;
            Check("target_not_found result does not leak the session token", rawResult != null && !TextSanitizer.ContainsToken(rawResult, valid.Token));
            Check("target_not_found message explains that the agent never launches the IDE", res != null && (Json.GetString(res, "message") ?? "").IndexOf("never launches", StringComparison.OrdinalIgnoreCase) >= 0);
            Check("no resident heartbeat was written by handle-mode processing", !File.Exists(heartbeatPath));

            // 9. Fixture project files were never modified by the agent.
            bool untouched = true;
            foreach (Fixture f in new Fixture[] { inv, exp, mal, claimed, existing, stale, valid, none })
            {
                if (File.Exists(f.ProjectPath) && File.ReadAllText(f.ProjectPath) != "unchanged") untouched = false;
            }
            Check("prepared project files are never modified by the agent", untouched);
        }

        // ------------------------------------------------------------------ storage

        private static void TestStorage(string baseDir)
        {
            Storage.TryDelete(Path.Combine(baseDir, "auto-attach", "agent.json"));
            string dir = Path.Combine(baseDir, "storage");
            Directory.CreateDirectory(dir);

            string target = Path.Combine(dir, "sample.json");
            Storage.AtomicWriteAllText(target, "{\"v\":\"first\"}");
            Storage.AtomicWriteAllText(target, "{\"v\":\"second\",\"u\":\"Проекты\"}");
            Check("atomic write creates and then replaces a file without a leftover .tmp", File.Exists(target) && !File.Exists(target + ".tmp"));
            bool tooLarge;
            string read = Storage.ReadTextLimited(target, 4096, out tooLarge);
            Check("atomic replace keeps the newest UTF-8 content", read == "{\"v\":\"second\",\"u\":\"Проекты\"}");

            string claim = Path.Combine(dir, "auto-attach.claimed");
            bool already;
            bool first = Storage.TryCreateClaim(claim, "id-1", out already);
            bool second = Storage.TryCreateClaim(claim, "id-2", out already);
            Check("claim file is exclusive: first CreateNew wins, second sees it exists", first && !second && already && File.ReadAllText(claim) == "id-1");
            Storage.TryDelete(claim);
            bool third = Storage.TryCreateClaim(claim, "id-3", out already);
            Check("claim can be recreated after removal", third && !already);
            Storage.TryDelete(claim);

            string big = Path.Combine(dir, "big.txt");
            File.WriteAllText(big, new string('a', 5000), Storage.Utf8NoBom);
            bool limitFlag;
            string limited = Storage.ReadTextLimited(big, 100, out limitFlag);
            Check("oversized files are rejected by size limit", limited == null && limitFlag);

            string bomFile = Path.Combine(dir, "bom.json");
            File.WriteAllText(bomFile, "{\"x\":\"Привет\"}", new UTF8Encoding(true));
            bool bomFlag;
            string bomRead = Storage.ReadTextLimited(bomFile, 4096, out bomFlag);
            Dictionary<string, object> bomObj;
            bool bomOk = bomRead != null && Json.TryParseObject(bomRead, out bomObj) && Json.GetString(bomObj, "x") == "Привет";
            Check("reader tolerates a UTF-8 BOM", bomOk);

            string res = Path.Combine(dir, "auto-attach.result.json");
            Storage.AtomicWriteAllText(res, "{\"protocol\":1,\"requestId\":\"abc\",\"status\":\"failed\",\"code\":\"timeout\",\"message\":\"m\"}");
            Check("ReadResultRequestId returns the requestId of a protocol-1 result", Storage.ReadResultRequestId(res) == "abc");
            Storage.AtomicWriteAllText(res, "{\"protocol\":2,\"requestId\":\"abc\"}");
            Check("ReadResultRequestId ignores other protocols", Storage.ReadResultRequestId(res) == null);
            Storage.AtomicWriteAllText(res, "not json");
            Check("ReadResultRequestId ignores malformed results", Storage.ReadResultRequestId(res) == null);

            string deep = Path.Combine(dir, "nested", "deeper", "file.txt");
            bool threw = false;
            try { Storage.AtomicWriteAllText(deep, "x"); }
            catch (Exception) { threw = true; }
            Check("atomic write fails explicitly when the parent directory is missing", threw && !File.Exists(deep));
        }
    }
}
