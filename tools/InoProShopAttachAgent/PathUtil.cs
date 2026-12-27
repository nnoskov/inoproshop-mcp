using System;
using System.IO;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Windows path normalisation and containment rules. All comparisons are
    /// case-insensitive full-path comparisons; trailing separators and forward
    /// slashes are normalised away.
    /// </summary>
    internal static class PathUtil
    {
        public static string Normalize(string path)
        {
            if (path == null) return "";
            string trimmed = path.Trim().Trim('"');
            if (trimmed.Length == 0) return "";
            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception)
            {
                return "";
            }
            return TrimTrailingSeparators(full);
        }

        public static string TrimTrailingSeparators(string full)
        {
            if (string.IsNullOrEmpty(full)) return "";
            string root = "";
            try { root = Path.GetPathRoot(full); } catch (Exception) { root = ""; }
            while (full.Length > 1 && (full[full.Length - 1] == '\\' || full[full.Length - 1] == '/'))
            {
                if (root.Length > 0 && string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) break;
                full = full.Substring(0, full.Length - 1);
            }
            return full;
        }

        public static bool IsRooted(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try { return Path.IsPathRooted(path.Trim()); }
            catch (Exception) { return false; }
        }

        /// <summary>Normalised case-insensitive equality of two absolute paths.</summary>
        public static bool SamePath(string a, string b)
        {
            string na = Normalize(a);
            string nb = Normalize(b);
            return na.Length > 0 && nb.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsHex24(string value)
        {
            if (value == null || value.Length != 24) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>
        /// A session directory must be a direct child of the session root whose name is
        /// exactly 24 lowercase hex characters. Rejects traversal, nesting and upper case.
        /// </summary>
        public static bool IsValidSessionDir(string sessionRoot, string candidate, out string normalized, out string error)
        {
            normalized = "";
            error = null;
            string root = Normalize(sessionRoot);
            if (root.Length == 0)
            {
                error = "Session root is invalid.";
                return false;
            }
            if (string.IsNullOrEmpty(candidate) || !IsRooted(candidate))
            {
                error = "Session directory must be an absolute path.";
                return false;
            }
            string dir = Normalize(candidate);
            if (dir.Length == 0)
            {
                error = "Session directory path is invalid.";
                return false;
            }
            string parent = "";
            try { parent = Normalize(Path.GetDirectoryName(dir)); } catch (Exception) { parent = ""; }
            string name = "";
            try { name = Path.GetFileName(dir); } catch (Exception) { name = ""; }
            if (!IsHex24(name))
            {
                error = "Session directory name must be exactly 24 lowercase hex characters.";
                return false;
            }
            if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
            {
                error = "Session directory must be a direct child of the session root.";
                return false;
            }
            normalized = dir;
            return true;
        }

        public static bool IsReparsePoint(string path)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                return (attributes & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool IsExistingReparsePoint(string path)
        {
            try
            {
                if (!Directory.Exists(path) && !File.Exists(path)) return false;
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>File name used in diagnostics; never throws.</summary>
        public static string FileName(string path)
        {
            try { return Path.GetFileName(path ?? ""); }
            catch (Exception) { return path ?? ""; }
        }
    }
}
