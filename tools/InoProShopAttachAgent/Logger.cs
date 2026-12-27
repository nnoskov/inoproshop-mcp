using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Appends timestamped lines to &lt;sessionRoot&gt;\auto-attach\agent.log and mirrors
    /// them to the console. Best effort: logging never fails a request and callers
    /// never pass tokens or attachment content.
    /// </summary>
    internal sealed class Logger
    {
        private static readonly object Gate = new object();
        private readonly string _logPath;
        private readonly bool _verbose;
        private readonly bool _echo;
        private readonly int _pid;

        public Logger(string sessionRoot, bool verbose, bool echo)
        {
            _verbose = verbose;
            _echo = echo;
            _pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            _logPath = "";
            if (!string.IsNullOrEmpty(sessionRoot))
            {
                try
                {
                    string dir = Path.Combine(sessionRoot, FileNames.AutoAttachDir);
                    Directory.CreateDirectory(dir);
                    _logPath = Path.Combine(dir, FileNames.Log);
                }
                catch (Exception)
                {
                    _logPath = "";
                }
            }
        }

        public string LogPath { get { return _logPath; } }

        public void Debug(string message)
        {
            if (_verbose) Write("DEBUG", message);
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message)
        {
            Write("ERROR", message);
        }

        private void Write(string level, string message)
        {
            string clean = TextSanitizer.OneLine(message, 3000);
            string line = Clock.Iso(Clock.NowMs()) + " [" + level + "] pid=" + _pid.ToString(CultureInfo.InvariantCulture) + " " + clean;
            if (_echo)
            {
                try
                {
                    if (level == "ERROR" || level == "WARN") Console.Error.WriteLine(line);
                    else Console.Out.WriteLine(line);
                }
                catch (Exception)
                {
                    // no console available
                }
            }
            if (_logPath.Length == 0) return;
            lock (Gate)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        using (FileStream fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write,
                            FileShare.ReadWrite | FileShare.Delete))
                        {
                            byte[] bytes = Storage.Utf8NoBom.GetBytes(line + "\r\n");
                            fs.Write(bytes, 0, bytes.Length);
                            fs.Flush();
                        }
                        return;
                    }
                    catch (Exception)
                    {
                        System.Threading.Thread.Sleep(20);
                    }
                }
            }
        }
    }
}
