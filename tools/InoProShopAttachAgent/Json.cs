using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Small JSON layer: parsing uses JavaScriptSerializer from System.Web.Extensions
    /// (part of .NET Framework, no NuGet); serialization is explicit so key order,
    /// null handling and UTF-8 output stay under our control.
    /// </summary>
    internal static class Json
    {
        private const int MaxDepthRecursion = 24;

        public static bool TryParseObject(string text, out Dictionary<string, object> obj)
        {
            obj = null;
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 2 * 1024 * 1024;
                serializer.RecursionLimit = MaxDepthRecursion;
                object parsed = serializer.DeserializeObject(text);
                Dictionary<string, object> dict = parsed as Dictionary<string, object>;
                if (dict == null) return false;
                obj = dict;
                return true;
            }
            catch (Exception)
            {
                // Deliberately swallow the exception text: deserializer errors can echo
                // file content, and attachment.json contains the session token.
                return false;
            }
        }

        public static string GetString(Dictionary<string, object> obj, string key)
        {
            if (obj == null) return null;
            object value;
            if (!obj.TryGetValue(key, out value)) return null;
            return value as string;
        }

        public static bool GetBool(Dictionary<string, object> obj, string key)
        {
            if (obj == null) return false;
            object value;
            if (!obj.TryGetValue(key, out value)) return false;
            if (value is bool) return (bool)value;
            return false;
        }

        public static bool TryGetLong(Dictionary<string, object> obj, string key, out long value)
        {
            value = 0;
            if (obj == null) return false;
            object raw;
            if (!obj.TryGetValue(key, out raw) || raw == null) return false;
            if (raw is int) { value = (int)raw; return true; }
            if (raw is long) { value = (long)raw; return true; }
            if (raw is short) { value = (short)raw; return true; }
            if (raw is uint) { value = (uint)raw; return true; }
            if (raw is ushort) { value = (ushort)raw; return true; }
            if (raw is byte) { value = (byte)raw; return true; }
            if (raw is decimal)
            {
                decimal d = (decimal)raw;
                if (d != decimal.Truncate(d) || d < long.MinValue || d > long.MaxValue) return false;
                value = (long)d;
                return true;
            }
            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d) || double.IsInfinity(d)) return false;
                if (d != Math.Truncate(d) || d < -9.0e15 || d > 9.0e15) return false;
                value = (long)d;
                return true;
            }
            return false;
        }

        /// <summary>Escapes a string for a JSON string literal (UTF-8 output keeps non-ASCII raw).</summary>
        public static string Escape(string value)
        {
            if (value == null) return "";
            StringBuilder sb = new StringBuilder(value.Length + 16);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
