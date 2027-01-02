using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace InoProShopAttachAgent
{
    internal sealed class TargetWindow
    {
        public IntPtr Hwnd;
        public int Pid;
        public string Title = "";
    }

    internal sealed class WindowInfo
    {
        public IntPtr Hwnd;
        public int Pid;
        public string ClassName = "";
        public string Title = "";
        public bool Visible;
    }

    internal sealed class TargetSearchResult
    {
        public List<TargetWindow> Candidates = new List<TargetWindow>();
        public bool EmptyFallback;
        public string Diagnostic = "";
    }

    /// <summary>
    /// Finds the already-open InoProShop main window for the requested executable
    /// and project. Never launches, activates by title only, or picks a window whose
    /// title does not match the project.
    /// </summary>
    internal static class TargetFinder
    {
        private static readonly Dictionary<int, string> ImagePathCache = new Dictionary<int, string>();

        public static List<WindowInfo> EnumerateTopLevel()
        {
            List<WindowInfo> list = new List<WindowInfo>();
            Native.EnumWindowsProc callback = delegate(IntPtr hwnd, IntPtr lparam)
            {
                WindowInfo info = new WindowInfo();
                info.Hwnd = hwnd;
                info.Pid = Native.GetWindowPid(hwnd);
                info.ClassName = Native.GetClassName(hwnd);
                info.Title = Native.GetWindowText(hwnd);
                info.Visible = Native.IsWindowVisible(hwnd);
                list.Add(info);
                return true;
            };
            Native.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return list;
        }

        public static List<WindowInfo> GetVisibleDialogs(int pid)
        {
            List<WindowInfo> result = new List<WindowInfo>();
            List<WindowInfo> all = EnumerateTopLevel();
            for (int i = 0; i < all.Count; i++)
            {
                WindowInfo w = all[i];
                if (w.Pid != pid) continue;
                if (!w.Visible) continue;
                if (!string.Equals(w.ClassName, "#32770", StringComparison.Ordinal)) continue;
                result.Add(w);
            }
            return result;
        }

        /// <summary>Best-effort image path that works across integrity levels.</summary>
        public static string GetProcessImagePath(int pid)
        {
            string cached;
            if (ImagePathCache.TryGetValue(pid, out cached)) return cached;
            string result = "";
            IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (Native.QueryFullProcessImageNameW(handle, 0, sb, ref size))
                    {
                        result = sb.ToString().TrimEnd('\0');
                    }
                }
                finally
                {
                    Native.CloseHandle(handle);
                }
            }
            if (result.Length == 0)
            {
                try
                {
                    using (Process p = Process.GetProcessById(pid))
                    {
                        result = p.MainModule.FileName;
                    }
                }
                catch (Exception)
                {
                    result = "";
                }
            }
            ImagePathCache[pid] = result;
            return result;
        }

        /// <summary>
        /// Title matching: the full project path, or the project file name with file-name
        /// boundaries (so "foo.project" does not match "bar-foo.project"). A trailing "*"
        /// (modified marker) is accepted after the file name.
        /// </summary>
        public static bool TitleMatchesProject(string title, string projectFullPath)
        {
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(projectFullPath)) return false;
            string t = title.ToLowerInvariant();
            string full = projectFullPath.ToLowerInvariant().TrimEnd('\\', '/');
            if (full.Length > 0)
            {
                int fullIndex = 0;
                while (fullIndex <= t.Length - full.Length)
                {
                    fullIndex = t.IndexOf(full, fullIndex, StringComparison.Ordinal);
                    if (fullIndex < 0) break;
                    if (HasFileBoundary(t, fullIndex, full.Length)) return true;
                    fullIndex += 1;
                }
            }
            string file = PathUtil.FileName(full);
            if (file.Length == 0) return false;
            int index = 0;
            while (index <= t.Length - file.Length)
            {
                index = t.IndexOf(file, index, StringComparison.Ordinal);
                if (index < 0) return false;
                if (HasFileBoundary(t, index, file.Length)) return true;
                index += 1;
            }
            return false;
        }

        /// <summary>
        /// An InoProShop main window with no project open has only the profile title
        /// (for example "InoProShop(V1.10.0.3)"). The agent may attach to such an
        /// empty window so MCP can open the requested project through the watcher.
        /// </summary>
        public static bool TitleIsEmptyApp(string title, string profileName)
        {
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(profileName)) return false;
            return string.Equals(title.Trim(), profileName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// A matched path/file name must stand on its own in the window title: not part of
        /// a longer file name ("foo.project" must not match "bar-foo.project" or
        /// "foo.projectbackup"). A trailing "*" (modified marker) and the " - InoProShop"
        /// suffix are accepted.
        /// </summary>
        private static bool HasFileBoundary(string t, int index, int length)
        {
            bool leftOk = index == 0 || t[index - 1] == '\\' || t[index - 1] == '/' || t[index - 1] == ' ' || t[index - 1] == '\t' || t[index - 1] == '"';
            int end = index + length;
            bool rightOk = end == t.Length || t[end] == ' ' || t[end] == '*' || t[end] == '-' || t[end] == '\t' || t[end] == ']' || t[end] == ')' || t[end] == '"';
            return leftOk && rightOk;
        }

        public static TargetSearchResult Find(string codesysPath, string projectPath, string profileName)
        {
            TargetSearchResult result = new TargetSearchResult();
            List<WindowInfo> windows = EnumerateTopLevel();
            List<string> otherTitles = new List<string>();
            List<TargetWindow> projectCandidates = new List<TargetWindow>();
            List<TargetWindow> emptyCandidates = new List<TargetWindow>();
            int selfPid = Process.GetCurrentProcess().Id;
            int exeWindows = 0;

            for (int i = 0; i < windows.Count; i++)
            {
                WindowInfo w = windows[i];
                if (w.Pid == selfPid || w.Pid <= 0) continue;
                if (!w.Visible) continue;
                if (w.Title.Length == 0) continue;
                if (string.Equals(w.ClassName, "#32770", StringComparison.Ordinal)) continue;
                string image = GetProcessImagePath(w.Pid);
                if (image.Length == 0) continue;
                if (!PathUtil.SamePath(image, codesysPath)) continue;
                exeWindows++;
                if (TitleMatchesProject(w.Title, projectPath))
                {
                    TargetWindow candidate = new TargetWindow();
                    candidate.Hwnd = w.Hwnd;
                    candidate.Pid = w.Pid;
                    candidate.Title = w.Title;
                    projectCandidates.Add(candidate);
                }
                else if (TitleIsEmptyApp(w.Title, profileName))
                {
                    TargetWindow candidate = new TargetWindow();
                    candidate.Hwnd = w.Hwnd;
                    candidate.Pid = w.Pid;
                    candidate.Title = w.Title;
                    emptyCandidates.Add(candidate);
                }
                else if (otherTitles.Count < 4)
                {
                    otherTitles.Add("pid " + w.Pid + ": " + Truncate(w.Title, 140));
                }
            }

            if (projectCandidates.Count > 0)
            {
                result.Candidates.AddRange(projectCandidates);
            }
            else if (emptyCandidates.Count > 0)
            {
                // No window shows the requested project. An empty InoProShop window
                // is the only safe fallback: the watcher is installed there first,
                // and connect_to_open_project then opens the target through it.
                result.Candidates.AddRange(emptyCandidates);
                result.EmptyFallback = true;
            }

            if (result.Candidates.Count == 0)
            {
                string exe = PathUtil.FileName(codesysPath);
                string project = PathUtil.FileName(projectPath);
                if (exeWindows > 0)
                {
                    result.Diagnostic = "No InoProShop window shows project " + project
                        + " and no empty InoProShop window for profile '" + profileName + "' was found. Found " + exe
                        + " window(s) for another project or title: " + string.Join("; ", otherTitles.ToArray()) + ".";
                }
                else
                {
                    result.Diagnostic = "No visible " + exe + " window was found. Open an empty InoProShop window (or open the project) first; the agent never launches the IDE.";
                }
            }
            return result;
        }

        public static bool IsStrictTargetForeground(TargetWindow target)
        {
            if (target == null) return false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == target.Hwnd) return true;
            return Native.IsChild(target.Hwnd, fg);
        }

        /// <summary>Target main window, its child, or its own popup menu (#32768) owns the input.</summary>
        public static bool IsTargetInputContext(TargetWindow target)
        {
            if (target == null) return false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == target.Hwnd || Native.IsChild(target.Hwnd, fg)) return true;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if ((int)pid != target.Pid) return false;
            string cls = Native.GetClassName(fg);
            return string.Equals(cls, "#32768", StringComparison.Ordinal);
        }

        /// <summary>Diagnostic: title of whatever currently has the foreground, if useful.</summary>
        public static string DescribeForeground()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return "none";
            return "pid " + Native.GetWindowPid(fg) + " class " + Native.GetClassName(fg) + " title [" + Truncate(Native.GetWindowText(fg), 100) + "]";
        }

        private static bool WaitForStrictForeground(TargetWindow target, int timeoutMs)
        {
            long start = Clock.NowMs();
            do
            {
                if (IsStrictTargetForeground(target)) return true;
                Thread.Sleep(40);
            } while (Clock.NowMs() - start < timeoutMs);
            return IsStrictTargetForeground(target);
        }

        private static void TapAlt()
        {
            Native.keybd_event(Native.VK_MENU, 0, 0, UIntPtr.Zero);
            Thread.Sleep(30);
            Native.keybd_event(Native.VK_MENU, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        /// <summary>
        /// Brings the target main window to the foreground with several standard
        /// fallbacks and verifies the result. Returns false when another window still
        /// owns the foreground; the caller must then not send any input.
        /// </summary>
        public static bool BringToForeground(TargetWindow target, Logger log)
        {
            if (target == null || !Native.IsWindow(target.Hwnd)) return false;
            if (!Native.IsWindowVisible(target.Hwnd)) return false;

            if (Native.IsIconic(target.Hwnd))
            {
                Native.ShowWindow(target.Hwnd, Native.SW_RESTORE);
                Thread.Sleep(220);
            }
            if (IsStrictTargetForeground(target)) return true;

            // 1. AttachThreadInput to both the current foreground thread and the target thread.
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                uint ignored;
                uint fgThread = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out ignored);
                uint targetThread = Native.GetWindowThreadProcessId(target.Hwnd, out ignored);
                uint selfThread = Native.GetCurrentThreadId();
                bool attachedFg = false;
                bool attachedTarget = false;
                try
                {
                    if (fgThread != 0 && fgThread != selfThread)
                    {
                        try { attachedFg = Native.AttachThreadInput(selfThread, fgThread, true); }
                        catch (Exception) { attachedFg = false; }
                    }
                    if (targetThread != 0 && targetThread != selfThread)
                    {
                        try { attachedTarget = Native.AttachThreadInput(selfThread, targetThread, true); }
                        catch (Exception) { attachedTarget = false; }
                    }
                    Native.BringWindowToTop(target.Hwnd);
                    Native.SetForegroundWindow(target.Hwnd);
                }
                finally
                {
                    if (attachedTarget) { try { Native.AttachThreadInput(selfThread, targetThread, false); } catch (Exception) { } }
                    if (attachedFg) { try { Native.AttachThreadInput(selfThread, fgThread, false); } catch (Exception) { } }
                }
            }
            catch (Exception ex)
            {
                log.Debug("BringToForeground attach-thread strategy failed: " + ex.GetType().Name);
            }
            if (WaitForStrictForeground(target, 300)) return true;

            // 2. ALT tap (temporarily releases the foreground lock) + SetForegroundWindow.
            try
            {
                TapAlt();
                Thread.Sleep(30);
                Native.SetForegroundWindow(target.Hwnd);
            }
            catch (Exception) { }
            if (WaitForStrictForeground(target, 300)) return true;

            // 3. Momentarily mark the target topmost, then restore.
            try
            {
                Native.SetWindowPos(target.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_SHOWWINDOW);
                Native.SetForegroundWindow(target.Hwnd);
                Native.SetWindowPos(target.Hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_SHOWWINDOW);
            }
            catch (Exception) { }
            if (WaitForStrictForeground(target, 350)) return true;

            // 4. SwitchToThisWindow as the last resort.
            try
            {
                Native.SwitchToThisWindow(target.Hwnd, true);
            }
            catch (Exception) { }
            if (WaitForStrictForeground(target, 350)) return true;

            log.Debug("BringToForeground failed; foreground is " + DescribeForeground());
            return false;
        }

        public static string DescribeDialogs(List<WindowInfo> dialogs)
        {
            if (dialogs == null || dialogs.Count == 0) return "none";
            List<string> parts = new List<string>();
            for (int i = 0; i < dialogs.Count && i < 4; i++)
            {
                string title = dialogs[i].Title;
                parts.Add(title.Length == 0 ? "(untitled dialog)" : Truncate(title, 120));
            }
            return string.Join("; ", parts.ToArray());
        }

        public static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= maxLength) return text;
            return text.Substring(0, Math.Max(0, maxLength - 3)) + "...";
        }
    }
}
