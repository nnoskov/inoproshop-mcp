using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Durable file helpers: UTF-8 (no BOM) reads/writes, atomic replace, claim files
    /// and retrying deletes. Every operation is safe against concurrent readers.
    /// </summary>
    internal static class Storage
    {
        public static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly UTF8Encoding Utf8Strict = new UTF8Encoding(false, true);

        /// <summary>Reads a UTF-8 text file (BOM tolerated). Returns null when missing/unreadable/too large/invalid UTF-8.</summary>
        public static string ReadTextLimited(string path, long maxBytes, out bool tooLarge)
        {
            tooLarge = false;
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists) return null;
                if (info.Length > maxBytes)
                {
                    tooLarge = true;
                    return null;
                }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(fs, Utf8Strict, true))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Writes text as UTF-8 without BOM, flushes to disk, then atomically replaces the target.</summary>
        public static void AtomicWriteAllText(string path, string content)
        {
            string tmp = path + ".tmp";
            byte[] bytes = Utf8NoBom.GetBytes(content ?? "");
            Exception last = null;
            bool written = false;
            for (int attempt = 0; attempt < 6 && !written; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }
                    written = true;
                }
                catch (IOException ex)
                {
                    last = ex;
                    Thread.Sleep(30 + attempt * 20);
                }
                catch (UnauthorizedAccessException ex)
                {
                    last = ex;
                    Thread.Sleep(30 + attempt * 20);
                }
            }
            if (!written) throw last ?? new IOException("Could not write temporary file " + tmp);

            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmp, path, null, true);
                        }
                        catch (IOException)
                        {
                            File.Delete(path);
                            File.Move(tmp, path);
                        }
                        catch (PlatformNotSupportedException)
                        {
                            File.Delete(path);
                            File.Move(tmp, path);
                        }
                    }
                    else
                    {
                        File.Move(tmp, path);
                    }
                    return;
                }
                catch (IOException ex)
                {
                    last = ex;
                    Thread.Sleep(40 + attempt * 25);
                }
                catch (UnauthorizedAccessException ex)
                {
                    last = ex;
                    Thread.Sleep(40 + attempt * 25);
                }
            }
            TryDelete(tmp);
            throw last ?? new IOException("Could not replace " + path);
        }

        public static bool TryDelete(string path)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    if (!File.Exists(path)) return true;
                }
                catch (Exception)
                {
                    // retry
                }
                Thread.Sleep(35 + attempt * 25);
            }
            return !File.Exists(path);
        }

        /// <summary>
        /// Creates the claim file exclusively (FileMode.CreateNew). Returns false when the
        /// claim already exists (another agent is handling the request).
        /// </summary>
        public static bool TryCreateClaim(string claimPath, string requestId, out bool alreadyExists)
        {
            alreadyExists = false;
            byte[] bytes = Utf8NoBom.GetBytes(requestId ?? "");
            try
            {
                using (FileStream fs = new FileStream(claimPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                return true;
            }
            catch (IOException)
            {
                if (File.Exists(claimPath))
                {
                    alreadyExists = true;
                    return false;
                }
                throw;
            }
        }

        /// <summary>Returns the requestId of an existing terminal result for protocol 1, or null.</summary>
        public static string ReadResultRequestId(string resultPath)
        {
            bool tooLarge;
            string text = ReadTextLimited(resultPath, 256 * 1024, out tooLarge);
            if (text == null) return null;
            Dictionary<string, object> obj;
            if (!Json.TryParseObject(text, out obj)) return null;
            long protocol;
            if (!Json.TryGetLong(obj, "protocol", out protocol) || protocol != AgentInfo.Protocol) return null;
            string requestId = Json.GetString(obj, "requestId");
            if (string.IsNullOrEmpty(requestId)) return null;
            return requestId;
        }
    }
}
