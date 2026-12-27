using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace InoProShopAttachAgent
{
    /// <summary>Wall-clock helpers (epoch milliseconds, UTC).</summary>
    internal static class Clock
    {
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - Epoch).TotalMilliseconds;
        }

        public static string Iso(long epochMs)
        {
            try
            {
                return Epoch.AddMilliseconds(epochMs).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "?";
            }
        }
    }

    /// <summary>Process liveness that works across integrity levels (EPERM means alive).</summary>
    internal static class ProcessUtil
    {
        public static bool IsAlive(int pid)
        {
            if (pid <= 0) return false;
            IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    uint code;
                    if (Native.GetExitCodeProcess(handle, out code)) return code == Native.STILL_ACTIVE;
                    return true;
                }
                finally
                {
                    Native.CloseHandle(handle);
                }
            }
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (error == 5) return true; // ERROR_ACCESS_DENIED: process exists
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return !p.HasExited;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Message and log sanitising. Tokens must never reach results or logs.</summary>
    internal static class TextSanitizer
    {
        private const int DefaultMaxMessage = 1800;

        /// <summary>Replaces any occurrence of the session token (case-insensitively) with [redacted].</summary>
        public static string RedactToken(string text, string token)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (string.IsNullOrEmpty(token)) return text;
            try
            {
                return Regex.Replace(text, Regex.Escape(token), "[redacted]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (Exception)
            {
                string[] parts = text.Split(new string[] { token }, StringSplitOptions.None);
                return string.Join("[redacted]", parts);
            }
        }

        public static bool ContainsToken(string text, string token)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token)) return false;
            return text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Collapses whitespace/newlines, trims, and truncates to maxLength characters.</summary>
        public static string OneLine(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder(Math.Min(text.Length, maxLength + 16));
            bool lastSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    if (!lastSpace && sb.Length > 0) sb.Append(' ');
                    lastSpace = true;
                }
                else
                {
                    sb.Append(c);
                    lastSpace = false;
                }
                if (sb.Length >= maxLength + 64) break;
            }
            string result = sb.ToString().Trim();
            if (result.Length > maxLength) result = result.Substring(0, Math.Max(0, maxLength - 3)) + "...";
            return result;
        }

        public static string CleanMessage(string text, string token)
        {
            return OneLine(RedactToken(text, token), DefaultMaxMessage);
        }
    }
}
