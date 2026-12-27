using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Resident mode: one agent per session root (named mutex), heartbeat refreshed
    /// every second at &lt;sessionRoot&gt;\auto-attach\agent.json, sequential processing
    /// of pending auto-attach requests. Continues after per-request failures.
    /// </summary>
    internal static class Resident
    {
        public const int ExitAlreadyRunning = 4;

        /// <summary>Per-root mutex name in the per-logon-session Local namespace (no backslashes).</summary>
        public static string MutexName(string sessionRoot)
        {
            string normalized = PathUtil.Normalize(sessionRoot).ToLowerInvariant();
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            }
            StringBuilder sb = new StringBuilder(24);
            for (int i = 0; i < 12; i++) sb.Append(hash[i].ToString("x2"));
            return "Local\\InoProShopAttachAgent-" + sb.ToString();
        }

        public static int Run(AgentOptions opt)
        {
            string root = opt.SessionRoot;
            string autoDir = Path.Combine(root, FileNames.AutoAttachDir);
            try
            {
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(autoDir);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("error: cannot create the session root or auto-attach directory (" + root + "): " + ex.Message);
                return 1;
            }

            Logger log = new Logger(root, opt.Verbose, true);
            int pid = Process.GetCurrentProcess().Id;
            bool elevated = Integrity.IsSelfElevated();
            string mutexName = MutexName(root);
            Mutex mutex = null;
            bool ownsMutex = false;
            HeartbeatPublisher heartbeat = null;
            ManualResetEvent stop = new ManualResetEvent(false);
            ConsoleCancelEventHandler cancelHandler = null;
            try
            {
                try
                {
                    mutex = new Mutex(true, mutexName, out ownsMutex);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
                catch (UnauthorizedAccessException)
                {
                    log.Error("A resident attach agent is already running for session root " + root + " (mutex access denied; it is probably elevated).");
                    Console.Error.WriteLine("error: a resident attach agent is already running for this session root (it is probably elevated).");
                    return ExitAlreadyRunning;
                }
                if (!ownsMutex)
                {
                    log.Error("A resident attach agent is already running for session root " + root + "; refusing to start a second one.");
                    Console.Error.WriteLine("error: a resident attach agent is already running for this session root. Only one resident is allowed per root.");
                    return ExitAlreadyRunning;
                }

                cancelHandler = delegate(object sender, ConsoleCancelEventArgs e)
                {
                    e.Cancel = true;
                    try { stop.Set(); } catch (Exception) { }
                };
                Console.CancelKeyPress += cancelHandler;

                try
                {
                    heartbeat = new HeartbeatPublisher(root, pid, elevated, log);
                    heartbeat.Start(Path.Combine(autoDir, FileNames.Heartbeat));

                    string timeoutDescription = opt.TimeoutSpecified
                        ? opt.TimeoutMs + " ms (explicit --timeout cap)"
                        : "request deadline, up to " + Timing.ResidentMaxWaitMs + " ms";
                    log.Info("Resident started: pid=" + pid + " elevated=" + (elevated ? "true" : "false") + " sessionRoot=" + root
                        + " pollMs=" + opt.PollMs + " waitBudget=" + timeoutDescription + " version=" + AgentInfo.Version);
                    if (!elevated)
                    {
                        log.Warn("Resident is not elevated (integrity below High); attaching to an elevated InoProShop will return elevation_required.");
                    }
                    Console.Out.WriteLine(AgentInfo.ProductName + " " + AgentInfo.Version + " resident is watching " + root
                        + " (pid " + pid + ", " + (elevated ? "elevated" : "not elevated") + "). Press Ctrl+C to stop.");

                    SessionProcessor processor = new SessionProcessor(opt, root, log, true);
                    while (!stop.WaitOne(0))
                    {
                        int processed = 0;
                        List<string> dirs = SessionScanner.Scan(root);
                        for (int i = 0; i < dirs.Count; i++)
                        {
                            if (stop.WaitOne(0)) break;
                            string dir = dirs[i];
                            if (!File.Exists(Path.Combine(dir, FileNames.Request))) continue;
                            ProcessResult outcome;
                            try
                            {
                                outcome = processor.Process(dir);
                            }
                            catch (Exception ex)
                            {
                                log.Error("Unexpected failure while processing session " + Path.GetFileName(dir) + ": " + ex.GetType().Name + ": " + ex.Message);
                                continue;
                            }
                            if (outcome == ProcessResult.ResultWritten) processed++;
                        }
                        if (processed == 0) stop.WaitOne(opt.PollMs);
                        else stop.WaitOne(40);
                    }
                    log.Info("Resident stop requested; exiting after the current request.");
                    return 0;
                }
                finally
                {
                    if (cancelHandler != null) Console.CancelKeyPress -= cancelHandler;
                    if (heartbeat != null) heartbeat.Dispose();
                    log.Info("Resident stopped.");
                }
            }
            finally
            {
                if (mutex != null)
                {
                    if (ownsMutex)
                    {
                        try { mutex.ReleaseMutex(); } catch (Exception) { }
                    }
                    try { mutex.Dispose(); } catch (Exception) { }
                }
                try { stop.Dispose(); } catch (Exception) { }
            }
        }
    }

    /// <summary>
    /// Refreshes the resident heartbeat once per second using atomic writes and removes
    /// it on graceful exit (only when the file still belongs to this process).
    /// </summary>
    internal sealed class HeartbeatPublisher : IDisposable
    {
        private readonly string _root;
        private readonly int _pid;
        private readonly bool _elevated;
        private readonly long _startedAt;
        private readonly Logger _log;
        private string _path = "";
        private Timer _timer;
        private int _disposed;

        public HeartbeatPublisher(string root, int pid, bool elevated, Logger log)
        {
            _root = root;
            _pid = pid;
            _elevated = elevated;
            _log = log;
            _startedAt = Clock.NowMs();
        }

        public void Start(string path)
        {
            _path = path;
            Write();
            _timer = new Timer(OnTick, null, 1000, 1000);
        }

        private void OnTick(object state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Write();
        }

        private void Write()
        {
            if (_path.Length == 0) return;
            try
            {
                ResidentHeartbeat hb = new ResidentHeartbeat();
                hb.Pid = _pid;
                hb.StartedAt = _startedAt;
                hb.HeartbeatAt = Clock.NowMs();
                hb.SessionRoot = _root;
                hb.Elevated = _elevated;
                Storage.AtomicWriteAllText(_path, hb.ToJson());
            }
            catch (Exception)
            {
                // Best effort: the next tick retries; the protocol treats an old heartbeat as stale.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                if (_timer != null) _timer.Dispose();
            }
            catch (Exception) { }
            try
            {
                if (_path.Length > 0 && File.Exists(_path))
                {
                    bool tooLarge;
                    string text = Storage.ReadTextLimited(_path, 16 * 1024, out tooLarge);
                    Dictionary<string, object> obj;
                    long pid = -1;
                    bool parsed = text != null && Json.TryParseObject(text, out obj) && Json.TryGetLong(obj, "pid", out pid);
                    if (!parsed || pid == _pid)
                    {
                        Storage.TryDelete(_path);
                        _log.Debug("Heartbeat removed on exit.");
                    }
                }
            }
            catch (Exception)
            {
                // best effort
            }
        }
    }
}
