using System;
using System.Runtime.InteropServices;

namespace InoProShopAttachAgent
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenMandatoryLabel
    {
        public SidAndAttributes Label;
    }

    /// <summary>
    /// Process integrity levels (mandatory labels). UIPI blocks window messages and
    /// synthetic input from a lower integrity process to a higher one, so the agent
    /// must know both levels before it ever touches the target window.
    /// </summary>
    internal static class Integrity
    {
        public const int UntrustedRid = 0x0000;
        public const int LowRid = 0x1000;
        public const int MediumRid = 0x2000;
        public const int HighRid = 0x3000;
        public const int SystemRid = 0x4000;

        public static bool TryGetSelfRid(out int rid)
        {
            return TryGetIntegrityRid(Native.GetCurrentProcess(), out rid);
        }

        public static bool TryGetProcessRid(int pid, out int rid)
        {
            rid = 0;
            if (pid <= 0) return false;
            IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero) return false;
            try
            {
                return TryGetIntegrityRid(handle, out rid);
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }

        private static bool TryGetIntegrityRid(IntPtr processHandle, out int rid)
        {
            rid = 0;
            IntPtr token = IntPtr.Zero;
            if (!Native.OpenProcessToken(processHandle, Native.TOKEN_QUERY, out token)) return false;
            try
            {
                int size = 0;
                Native.GetTokenInformation(token, Native.TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size <= 0) return false;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int returned;
                    if (!Native.GetTokenInformation(token, Native.TokenIntegrityLevel, buffer, size, out returned)) return false;
                    TokenMandatoryLabel label = (TokenMandatoryLabel)Marshal.PtrToStructure(buffer, typeof(TokenMandatoryLabel));
                    if (label.Label.Sid == IntPtr.Zero) return false;
                    IntPtr countPtr = Native.GetSidSubAuthorityCount(label.Label.Sid);
                    if (countPtr == IntPtr.Zero) return false;
                    int count = Marshal.ReadByte(countPtr);
                    if (count <= 0) return false;
                    IntPtr ridPtr = Native.GetSidSubAuthority(label.Label.Sid, (uint)(count - 1));
                    if (ridPtr == IntPtr.Zero) return false;
                    rid = Marshal.ReadInt32(ridPtr);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                Native.CloseHandle(token);
            }
        }

        /// <summary>The agent counts as elevated when its token integrity is High or above.</summary>
        public static bool IsElevatedRid(int rid)
        {
            return rid >= HighRid;
        }

        public static bool IsSelfElevated()
        {
            int rid;
            if (!TryGetSelfRid(out rid)) return false;
            return IsElevatedRid(rid);
        }

        public static string RidName(int rid)
        {
            if (rid >= SystemRid) return "System";
            if (rid >= HighRid) return "High";
            if (rid >= MediumRid) return "Medium";
            if (rid >= LowRid) return "Low";
            return "Untrusted";
        }
    }
}
