using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace InoProShopAttachAgent
{
    internal sealed class FileDialogInfo
    {
        public IntPtr Hwnd;
        public IntPtr EditHwnd;
        public IntPtr OpenButtonHwnd;
        public string Title = "";

        public string Describe()
        {
            string title = string.IsNullOrEmpty(Title) ? "(untitled)" : TargetFinder.Truncate(Title, 100);
            return "dialog [" + title + "]";
        }
    }

    /// <summary>
    /// Locates and drives the standard Windows "Open" dialog (class #32770) opened by
    /// Tools > Scripting > Execute Script File. The dialog is identified only by
    /// belonging to the target PID and by fixed common-dialog control IDs: file-name
    /// Edit 1148 and Open button 1. Titles are never used for identification.
    /// </summary>
    internal static class FileDialog
    {
        public const int FileNameEditId = 1148;
        public const int OpenButtonId = 1;
        public const uint WM_SETTEXT = 0x000C;
        public const uint BM_CLICK = 0x00F5;

        private sealed class ControlInfo
        {
            public IntPtr Hwnd;
            public string ClassName = "";
            public int Id;
            public bool Visible;
            public bool Enabled;
        }

        private static bool IsEditClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls.StartsWith("Edit", StringComparison.OrdinalIgnoreCase)
                || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                || cls.StartsWith("WindowsForms", StringComparison.OrdinalIgnoreCase) && cls.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsButtonClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls.StartsWith("Button", StringComparison.OrdinalIgnoreCase)
                || cls.StartsWith("WindowsForms", StringComparison.OrdinalIgnoreCase) && cls.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Dictionary<IntPtr, ControlInfo> DescribeControls(IntPtr dialogHwnd)
        {
            Dictionary<IntPtr, ControlInfo> map = new Dictionary<IntPtr, ControlInfo>();
            List<IntPtr> descendants = Native.GetDescendants(dialogHwnd);
            for (int i = 0; i < descendants.Count; i++)
            {
                IntPtr h = descendants[i];
                ControlInfo c = new ControlInfo();
                c.Hwnd = h;
                c.ClassName = Native.GetClassName(h);
                c.Id = Native.GetDlgCtrlID(h);
                c.Visible = Native.IsWindowVisible(h);
                c.Enabled = Native.IsWindowEnabled(h);
                map[h] = c;
            }
            return map;
        }

        private static bool HasAncestorFlag(IntPtr control, IntPtr dialog, Dictionary<IntPtr, ControlInfo> map,
            bool checkId1148, out bool sawCombo, out bool sawToolbar)
        {
            bool idMatch = false;
            sawCombo = false;
            sawToolbar = false;
            IntPtr current = control;
            int guard = 0;
            while (current != IntPtr.Zero && current != dialog && guard++ < 32)
            {
                ControlInfo info;
                if (map.TryGetValue(current, out info))
                {
                    if (checkId1148 && info.Id == FileNameEditId) idMatch = true;
                    if (info.ClassName.StartsWith("ComboBox", StringComparison.OrdinalIgnoreCase)) sawCombo = true;
                    if (info.ClassName.StartsWith("ToolbarWindow", StringComparison.OrdinalIgnoreCase)) sawToolbar = true;
                }
                IntPtr parent = Native.GetParent(current);
                if (parent == current) break;
                current = parent;
            }
            return idMatch;
        }

        /// <summary>Finds the file-name Edit (id 1148, nested under ComboBoxEx32/ComboBox).</summary>
        private static IntPtr FindFileNameEdit(IntPtr dialog, Dictionary<IntPtr, ControlInfo> map, bool requireEnabled)
        {
            IntPtr bestPrimary = IntPtr.Zero;
            int bestPrimaryScore = -1;
            IntPtr bestFallback = IntPtr.Zero;
            int bestFallbackScore = -1;

            foreach (KeyValuePair<IntPtr, ControlInfo> pair in map)
            {
                ControlInfo c = pair.Value;
                if (!c.Visible) continue;
                if (requireEnabled && !c.Enabled) continue;
                if (!IsEditClass(c.ClassName)) continue;
                bool sawCombo, sawToolbar;
                bool ancestorIdMatch = HasAncestorFlag(c.Hwnd, dialog, map, true, out sawCombo, out sawToolbar);
                bool selfIdMatch = c.Id == FileNameEditId;
                int score = 0;
                if (selfIdMatch) score += 8;
                if (ancestorIdMatch) score += 6;
                if (sawCombo) score += 2;
                if (sawToolbar) score -= 8;
                if ((selfIdMatch || ancestorIdMatch) && score > bestPrimaryScore)
                {
                    bestPrimaryScore = score;
                    bestPrimary = c.Hwnd;
                }
                else if (sawCombo && !sawToolbar && score > bestFallbackScore)
                {
                    bestFallbackScore = score;
                    bestFallback = c.Hwnd;
                }
            }
            if (bestPrimary != IntPtr.Zero) return bestPrimary;
            return bestFallback;
        }

        /// <summary>Finds the Open button: class Button, control id 1, visible (and enabled if required).</summary>
        private static IntPtr FindOpenButton(IntPtr dialog, Dictionary<IntPtr, ControlInfo> map, bool requireEnabled)
        {
            IntPtr firstAny = IntPtr.Zero;
            IntPtr preferred = IntPtr.Zero;
            foreach (KeyValuePair<IntPtr, ControlInfo> pair in map)
            {
                ControlInfo c = pair.Value;
                if (c.Id != OpenButtonId) continue;
                if (!c.Visible) continue;
                if (requireEnabled && !c.Enabled) continue;
                if (!IsButtonClass(c.ClassName)) continue;
                if (firstAny == IntPtr.Zero) firstAny = c.Hwnd;
                string text = Native.TryReadControlText(c.Hwnd, 64);
                if (text.Length == 0) text = Native.GetWindowText(c.Hwnd);
                string clean = text.Replace("&", "").Trim();
                if (clean.StartsWith("Open", StringComparison.OrdinalIgnoreCase)
                    || clean.StartsWith("Открыть", StringComparison.OrdinalIgnoreCase)
                    || clean.StartsWith("打开", StringComparison.Ordinal))
                {
                    preferred = c.Hwnd;
                    break;
                }
            }
            return preferred != IntPtr.Zero ? preferred : firstAny;
        }

        private static FileDialogInfo TryResolveDialog(WindowInfo window, bool requireEnabled)
        {
            if (window == null) return null;
            if (!string.Equals(window.ClassName, "#32770", StringComparison.Ordinal)) return null;
            if (!window.Visible) return null;
            if (!Native.IsWindow(window.Hwnd) || !Native.IsWindowVisible(window.Hwnd)) return null;
            Dictionary<IntPtr, ControlInfo> map = DescribeControls(window.Hwnd);
            IntPtr edit = FindFileNameEdit(window.Hwnd, map, requireEnabled);
            if (edit == IntPtr.Zero) return null;
            IntPtr open = FindOpenButton(window.Hwnd, map, requireEnabled);
            if (open == IntPtr.Zero) return null;
            FileDialogInfo dialog = new FileDialogInfo();
            dialog.Hwnd = window.Hwnd;
            dialog.EditHwnd = edit;
            dialog.OpenButtonHwnd = open;
            dialog.Title = window.Title;
            return dialog;
        }

        /// <summary>Resolves the script file dialog among candidate top-level windows of the target process.</summary>
        public static FileDialogInfo Resolve(List<WindowInfo> dialogs, int targetPid, bool requireEnabled)
        {
            if (dialogs == null) return null;
            for (int i = 0; i < dialogs.Count; i++)
            {
                WindowInfo w = dialogs[i];
                if (w.Pid != targetPid) continue;
                FileDialogInfo info = TryResolveDialog(w, requireEnabled);
                if (info != null) return info;
            }
            return null;
        }

        /// <summary>Enumerates top-level windows of the target process and resolves the file dialog.</summary>
        public static FileDialogInfo Find(int targetPid, bool requireEnabled)
        {
            if (targetPid <= 0) return null;
            return Resolve(TargetFinder.GetVisibleDialogs(targetPid), targetPid, requireEnabled);
        }

        /// <summary>
        /// Enters the prepared script path into the file dialog (WM_SETTEXT, verified by
        /// WM_GETTEXT read-back) and clicks Open (BM_CLICK), then waits for the dialog to
        /// close. Returns true only when the dialog closed, i.e. the script was submitted.
        /// </summary>
        public static bool Submit(FileDialogInfo dialog, string scriptPath, Logger log, out string code, out string message)
        {
            code = null;
            message = null;
            if (dialog == null || !Native.IsWindow(dialog.Hwnd))
            {
                code = Codes.DialogSubmitFailed;
                message = "The script file dialog closed before the path could be entered.";
                return false;
            }
            if (!Native.IsWindow(dialog.EditHwnd) || !Native.IsWindow(dialog.OpenButtonHwnd))
            {
                code = Codes.DialogSubmitFailed;
                message = "The script file dialog controls (file name edit / Open button) disappeared before use.";
                TryClose(dialog.Hwnd, log);
                return false;
            }

            // 1. Fill the file name edit and verify by read-back.
            bool textOk = false;
            string readBack = "";
            for (int attempt = 0; attempt < 2 && !textOk; attempt++)
            {
                IntPtr sent = Native.SendMessageString(dialog.EditHwnd, WM_SETTEXT, IntPtr.Zero, scriptPath);
                Thread.Sleep(attempt == 0 ? 120 : 220);
                readBack = Native.TryReadControlText(dialog.EditHwnd, 1024);
                if (sent != IntPtr.Zero && string.Equals(readBack, scriptPath, StringComparison.OrdinalIgnoreCase)) textOk = true;
            }
            if (!textOk)
            {
                code = Codes.DialogSubmitFailed;
                message = "Failed to enter the prepare script path into the file dialog (read-back mismatch).";
                log.Debug("File dialog edit text read-back was [" + TargetFinder.Truncate(readBack, 200) + "]");
                TryClose(dialog.Hwnd, log);
                return false;
            }

            // 2. Click Open (posted, so a modal error raised by the dialog cannot block us).
            bool posted = Native.PostMessage(dialog.OpenButtonHwnd, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            if (!posted)
            {
                code = Codes.DialogSubmitFailed;
                message = "Failed to click Open in the script file dialog (PostMessage BM_CLICK failed).";
                TryClose(dialog.Hwnd, log);
                return false;
            }

            // 3. Wait for the dialog to close.
            long start = Clock.NowMs();
            while (Clock.NowMs() - start < 5000)
            {
                if (!Native.IsWindow(dialog.Hwnd) || !Native.IsWindowVisible(dialog.Hwnd))
                {
                    Thread.Sleep(80);
                    return true;
                }
                Thread.Sleep(100);
            }

            string extra = "";
            List<WindowInfo> dialogs = TargetFinder.GetVisibleDialogs(Native.GetWindowPid(dialog.Hwnd));
            if (dialogs.Count > 0) extra = " Visible dialogs: " + TargetFinder.DescribeDialogs(dialogs) + ".";
            code = Codes.DialogSubmitFailed;
            message = "The script file dialog did not close within 5 s after clicking Open." + extra;
            TryClose(dialog.Hwnd, log);
            return false;
        }

        /// <summary>Best-effort close of our own file dialog so the IDE is not left blocked.</summary>
        public static void TryClose(IntPtr dialogHwnd, Logger log)
        {
            if (dialogHwnd == IntPtr.Zero || !Native.IsWindow(dialogHwnd)) return;
            try
            {
                Native.PostMessage(dialogHwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                long start = Clock.NowMs();
                while (Clock.NowMs() - start < 1200)
                {
                    if (!Native.IsWindow(dialogHwnd) || !Native.IsWindowVisible(dialogHwnd)) return;
                    Thread.Sleep(80);
                }
                Native.PostMessage(dialogHwnd, Native.WM_COMMAND, new IntPtr(Native.IDCANCEL), IntPtr.Zero);
                Thread.Sleep(300);
                if (Native.IsWindow(dialogHwnd) && Native.IsWindowVisible(dialogHwnd))
                {
                    log.Debug("File dialog could not be closed automatically; it may remain open in InoProShop.");
                }
            }
            catch (Exception)
            {
                // best effort
            }
        }

        /// <summary>
        /// Reads user-visible text from a modal dialog for diagnostics. The session
        /// token is never returned: if the raw text contains it, text is omitted.
        /// </summary>
        public static string TryReadDialogText(IntPtr dialogHwnd, string token)
        {
            try
            {
                List<string> parts = new List<string>();
                string title = Native.GetWindowText(dialogHwnd);
                if (title.Length > 0) parts.Add(title);
                List<IntPtr> descendants = Native.GetDescendants(dialogHwnd);
                for (int i = 0; i < descendants.Count; i++)
                {
                    IntPtr h = descendants[i];
                    string cls = Native.GetClassName(h);
                    bool isStatic = cls.StartsWith("Static", StringComparison.OrdinalIgnoreCase);
                    bool isEdit = cls.StartsWith("Edit", StringComparison.OrdinalIgnoreCase) || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
                    if (!isStatic && !isEdit) continue;
                    string text = Native.TryReadControlText(h, 500);
                    if (text.Length > 0) parts.Add(text);
                    if (parts.Count >= 10) break;
                }
                string raw = string.Join(" ", parts.ToArray());
                if (raw.Trim().Length == 0) return "";
                if (TextSanitizer.ContainsToken(raw, token))
                {
                    return "[dialog text omitted: it contained sensitive data]";
                }
                return TextSanitizer.RedactToken(TextSanitizer.OneLine(raw, 700), token);
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
