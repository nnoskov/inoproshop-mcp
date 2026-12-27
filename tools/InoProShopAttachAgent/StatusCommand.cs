using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Read-only status: resident heartbeat + mutex, and prepared sessions under the
    /// root. Never writes files, never creates directories, never prints tokens.
    /// </summary>
    internal static class StatusCommand
    {
        public static int Run(AgentOptions opt)
        {
            string root = opt.SessionRoot;
            Console.Out.WriteLine(AgentInfo.ProductName + " " + AgentInfo.Version + " status");
            Console.Out.WriteLine("session root: " + root);
            if (!Directory.Exists(root))
            {
                Console.Out.WriteLine("session root does not exist yet (no heartbeat, no sessions).");
                return 0;
            }

            bool mutexHeld = MutexHeldByOther(root);
            string heartbeatPath = Path.Combine(root, FileNames.AutoAttachDir, FileNames.Heartbeat);
            bool tooLarge;
            string heartbeatText = File.Exists(heartbeatPath) ? Storage.ReadTextLimited(heartbeatPath, 16 * 1024, out tooLarge) : null;
            Dictionary<string, object> hb = null;
            bool parsed = false;
            if (heartbeatText != null) parsed = Json.TryParseObject(heartbeatText, out hb);

            if (!parsed)
            {
                Console.Out.WriteLine("heartbeat: " + (File.Exists(heartbeatPath) ? "unreadable" : "absent") + " (" + heartbeatPath + ")");
                Console.Out.WriteLine("resident agent: " + (mutexHeld ? "running (mutex held, heartbeat missing)" : "not running"));
            }
            else
            {
                long pid, heartbeatAt, startedAt;
                Json.TryGetLong(hb, "pid", out pid);
                Json.TryGetLong(hb, "heartbeatAt", out heartbeatAt);
                Json.TryGetLong(hb, "startedAt", out startedAt);
                string version = Json.GetString(hb, "version");
                string hbRoot = Json.GetString(hb, "sessionRoot");
                bool elevated = Json.GetBool(hb, "elevated");
                int pidInt = pid > int.MaxValue || pid < int.MinValue ? 0 : (int)pid;
                bool alive = ProcessUtil.IsAlive(pidInt);
                long now = Clock.NowMs();
                long age = now - heartbeatAt;
                bool fresh = heartbeatAt > 0 && age <= 5000;
                bool rootMatch = PathUtil.SamePath(hbRoot, root);
                bool running = alive && fresh && rootMatch;
                Console.Out.WriteLine("heartbeat: pid=" + pid.ToString(CultureInfo.InvariantCulture) + " version=" + (version ?? "?")
                    + " elevated=" + (elevated ? "true" : "false") + " startedAt=" + Clock.Iso(startedAt)
                    + " heartbeatAt=" + Clock.Iso(heartbeatAt) + " ageMs=" + age.ToString(CultureInfo.InvariantCulture)
                    + " rootMatches=" + (rootMatch ? "true" : "false"));
                Console.Out.WriteLine("resident agent: " + (running ? "running" : "not running (heartbeat is stale, dead or for another root)")
                    + " [mutex " + (mutexHeld ? "held" : "not held") + "]");
            }

            List<string> dirs = SessionScanner.Scan(root);
            Console.Out.WriteLine("sessions: " + dirs.Count.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < dirs.Count; i++)
            {
                string dir = dirs[i];
                string id = Path.GetFileName(dir);
                string attachmentState = "missing";
                AttachmentInfo att = null;
                string attachmentPath = Path.Combine(dir, FileNames.Attachment);
                if (File.Exists(attachmentPath))
                {
                    string text = Storage.ReadTextLimited(attachmentPath, 256 * 1024, out tooLarge);
                    Dictionary<string, object> obj;
                    if (text != null && Json.TryParseObject(text, out obj))
                    {
                        att = AttachmentInfo.FromJson(obj);
                        attachmentState = "present";
                    }
                    else
                    {
                        attachmentState = "invalid";
                    }
                }
                string watcher = "unknown";
                int watcherPid = 0;
                if (att != null)
                {
                    ReadyEvaluation eval = Readiness.Evaluate(dir, id, att);
                    watcher = eval.Ready ? "ready" : "not-ready";
                    watcherPid = eval.WatcherPid;
                }
                bool pending = File.Exists(Path.Combine(dir, FileNames.Request));
                bool claimed = File.Exists(Path.Combine(dir, FileNames.Claim));
                bool hasResult = File.Exists(Path.Combine(dir, FileNames.Result));
                string project = att != null ? PathUtil.FileName(att.ProjectFilePath) : "?";
                Console.Out.WriteLine("  " + id + " project=" + project + " attachment=" + attachmentState
                    + " watcher=" + watcher + (watcherPid > 0 ? "(pid " + watcherPid.ToString(CultureInfo.InvariantCulture) + ")" : "")
                    + " request=" + (pending ? "pending" : "none")
                    + " claim=" + (claimed ? "yes" : "no")
                    + " result=" + (hasResult ? "present" : "none"));
                if (opt.Verbose)
                {
                    Console.Out.WriteLine("    dir: " + dir);
                }
            }
            return 0;
        }

        /// <summary>True when some process holds the per-root resident mutex (including an elevated one).</summary>
        private static bool MutexHeldByOther(string root)
        {
            string name = Resident.MutexName(root);
            Mutex existing;
            try
            {
                if (!Mutex.TryOpenExisting(name, out existing)) return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            using (existing)
            {
                bool acquired = false;
                try
                {
                    acquired = existing.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                catch (Exception)
                {
                    return false;
                }
                if (acquired)
                {
                    try { existing.ReleaseMutex(); } catch (Exception) { }
                    return false;
                }
                return true;
            }
        }
    }
}
