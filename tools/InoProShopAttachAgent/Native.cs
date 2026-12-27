using System;
using System.Runtime.InteropServices;
using System.Text;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Win32 P/Invoke used by the attach automation. No WinForms, no UIAutomation,
    /// no external packages: only user32 / kernel32 / advapi32.
    /// </summary>
    internal static class Native
    {
        // Window / input constants
        public const int SW_RESTORE = 9;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const byte VK_MENU = 0x12;
        public const byte VK_RETURN = 0x0D;
        public const byte VK_ESCAPE = 0x1B;
        public const byte VK_DOWN = 0x28;
        public const byte VK_RIGHT = 0x27;
        public const byte VK_T = 0x54;

        public const uint BM_CLICK = 0x00F5;
        public const uint WM_SETTEXT = 0x000C;
        public const uint WM_GETTEXT = 0x000D;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_COMMAND = 0x0111;
        public const int IDCANCEL = 2;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        public const uint GW_HWNDNEXT = 2;
        public const uint GW_CHILD = 5;

        public const uint SMTO_BLOCK = 0x0001;
        public const uint SMTO_ABORTIFHUNG = 0x0002;

        // Process / token constants
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenIntegrityLevel = 25;
        public const uint STILL_ACTIVE = 259;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);

        [DllImport("user32.dll")]
        public static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SendMessageString(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SendMessageBuffer(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageW", SetLastError = true)]
        public static extern IntPtr SendMessageSimple(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SendMessageTimeoutBuffer(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        public static extern bool SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation,
            int tokenInformationLength, out int returnLength);

        [DllImport("advapi32.dll")]
        public static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

        [DllImport("advapi32.dll")]
        public static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

        // ---- Small managed wrappers ----

        public static string GetWindowText(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            StringBuilder sb = new StringBuilder(1024);
            int n = GetWindowTextW(hWnd, sb, sb.Capacity);
            if (n <= 0) return "";
            return sb.ToString();
        }

        public static string GetClassName(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            StringBuilder sb = new StringBuilder(256);
            int n = GetClassNameW(hWnd, sb, sb.Capacity);
            if (n <= 0) return "";
            return sb.ToString();
        }

        public static int GetWindowPid(IntPtr hWnd)
        {
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            return (int)pid;
        }

        /// <summary>Direct children of a window (not recursive).</summary>
        public static System.Collections.Generic.List<IntPtr> GetDirectChildren(IntPtr parent)
        {
            System.Collections.Generic.List<IntPtr> list = new System.Collections.Generic.List<IntPtr>();
            if (parent == IntPtr.Zero) return list;
            IntPtr child = GetWindow(parent, GW_CHILD);
            int guard = 0;
            while (child != IntPtr.Zero && guard++ < 4096)
            {
                list.Add(child);
                child = GetWindow(child, GW_HWNDNEXT);
            }
            return list;
        }

        /// <summary>All descendant windows of a window, depth-first, in child order.</summary>
        public static System.Collections.Generic.List<IntPtr> GetDescendants(IntPtr parent)
        {
            System.Collections.Generic.List<IntPtr> result = new System.Collections.Generic.List<IntPtr>();
            CollectDescendants(parent, result, 0);
            return result;
        }

        private static void CollectDescendants(IntPtr parent, System.Collections.Generic.List<IntPtr> result, int depth)
        {
            if (depth > 24) return;
            System.Collections.Generic.List<IntPtr> children = GetDirectChildren(parent);
            for (int i = 0; i < children.Count; i++)
            {
                result.Add(children[i]);
                CollectDescendants(children[i], result, depth + 1);
            }
        }

        /// <summary>Reads a control's text with a timeout so a hung target cannot block the agent.</summary>
        public static string TryReadControlText(IntPtr hWnd, int maxChars)
        {
            if (hWnd == IntPtr.Zero || maxChars <= 0) return "";
            try
            {
                StringBuilder sb = new StringBuilder(maxChars + 1);
                IntPtr result;
                IntPtr ok = SendMessageTimeoutBuffer(hWnd, WM_GETTEXT, new IntPtr(maxChars), sb,
                    SMTO_ABORTIFHUNG | SMTO_BLOCK, 300, out result);
                if (ok == IntPtr.Zero) return "";
                return sb.ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static void SendKey(byte vk, bool extended)
        {
            uint down = extended ? KEYEVENTF_EXTENDEDKEY : 0;
            uint up = down | KEYEVENTF_KEYUP;
            keybd_event(vk, 0, down, UIntPtr.Zero);
            keybd_event(vk, 0, up, UIntPtr.Zero);
        }
    }
}
