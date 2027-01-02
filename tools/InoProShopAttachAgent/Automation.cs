using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// Drives the already-open InoProShop 1.10.0.3 window with synthetic keyboard
    /// input and Win32 messages:
    ///   Tools > Scripting > Execute Script File... (Alt+T, Down x5, Right, Enter)
    ///   filename edit (WM_SETTEXT, verified) + Open (BM_CLICK, verified by close)
    ///   then waits for the in-IDE watcher handshake (session.json + ready.signal).
    /// The agent never launches the IDE, never saves or edits the project, never
    /// touches any other dialog and never runs a script other than the prepared
    /// &lt;sessionDir&gt;\attach-watcher.py.
    /// </summary>
    internal sealed class Automation
    {
        private const int DialogWaitMs = 4500;
        private const int ErrorDialogGraceMs = 1200;

        private readonly Logger _log;
        private string _token = "";

        public Automation(Logger log)
        {
            _log = log;
        }

        private AutomationOutcome Fail(string code, string message, int? targetPid)
        {
            return AutomationOutcome.Fail(code, TextSanitizer.CleanMessage(message, _token), targetPid);
        }

        private AutomationOutcome Success(string message, int? targetPid)
        {
            return AutomationOutcome.Success(TextSanitizer.CleanMessage(message, _token), targetPid);
        }

        /// <summary>
        /// Runs the full attach flow. readyDeadlineMs is the absolute wall-clock deadline
        /// for the watcher handshake, effectiveWaitMs the budget it represents (used in
        /// diagnostics only).
        /// </summary>
        public AutomationOutcome Run(AttachRequest req, AttachmentInfo att, string sessionDir,
            long readyDeadlineMs, long effectiveWaitMs, long startedAtMs)
        {
            _token = att != null && att.Token != null ? att.Token : "";
            int? targetPid = null;
            try
            {
                // 0. An interactive desktop is required for menu input. Nothing is touched here.
                if (!Environment.UserInteractive)
                {
                    return Fail(Codes.NonInteractive,
                        "The agent is running in a non-interactive session (no visible desktop), so it cannot drive InoProShop's menus. Start the MCP server or the resident attach agent in the interactive desktop session.", null);
                }

                // 1. Find the already-open IDE main window for this exact exe + project.
                TargetSearchResult search = TargetFinder.Find(req.CodesysPath, req.ProjectFilePath, req.ProfileName);
                string chooseCode;
                string chooseMessage;
                TargetWindow target = ChooseTarget(search, req, out chooseCode, out chooseMessage);
                if (target == null) return Fail(chooseCode, chooseMessage, null);
                targetPid = target.Pid;
                _log.Debug("Target window: pid=" + target.Pid + " hwnd=0x" + target.Hwnd.ToInt64().ToString("X")
                    + " title=[" + TargetFinder.Truncate(target.Title, 160) + "]"
                    + (search.EmptyFallback ? " (empty IDE fallback)" : ""));

                // An already-complete handshake in the very same IDE process needs no UI input at all.
                ReadyEvaluation pre = Readiness.Evaluate(sessionDir, req.SessionId, att);
                if (pre.Ready && pre.WatcherPid == target.Pid)
                {
                    _log.Debug("Watcher already ready before UI action: " + pre.Summary);
                    return Success("Watcher was already ready (pid " + pre.WatcherPid + "); no UI action was required.", targetPid);
                }

                // 2. Integrity / UIPI check before any window message or input.
                int selfRid;
                int targetRid;
                if (!Integrity.TryGetSelfRid(out selfRid))
                {
                    return Fail(Codes.AgentError, "Unable to read the agent process integrity level; refusing to send UI input.", targetPid);
                }
                if (!Integrity.TryGetProcessRid(target.Pid, out targetRid))
                {
                    return Fail(Codes.AgentError, "Unable to read the integrity level of InoProShop (pid " + target.Pid
                        + "); refusing to send UI input because UIPI compatibility cannot be verified.", targetPid);
                }
                if (targetRid > selfRid)
                {
                    return Fail(Codes.ElevationRequired,
                        "InoProShop (pid " + target.Pid + ") runs at " + Integrity.RidName(targetRid) + " integrity, higher than this agent ("
                        + Integrity.RidName(selfRid) + "); Windows UIPI blocks UI input from this agent. Run InoProShopAttachAgent.exe (or the MCP server) as administrator, or start the elevated resident attach agent.", targetPid);
                }
                _log.Debug("Integrity: agent=" + Integrity.RidName(selfRid) + " target=" + Integrity.RidName(targetRid));
                if (targetRid == Integrity.HighRid && selfRid == Integrity.HighRid)
                {
                    _log.Debug("Both agent and target run at High integrity; UIPI input is permitted.");
                }

                // 3. A modal dialog already open in the target means "busy": never type into it.
                List<WindowInfo> existingDialogs = TargetFinder.GetVisibleDialogs(target.Pid);
                if (existingDialogs.Count > 0)
                {
                    return Fail(Codes.TargetBusy,
                        "InoProShop already has a dialog open (" + TargetFinder.DescribeDialogs(existingDialogs)
                        + "). Close it in the IDE and retry; the agent never interacts with other dialogs.", targetPid);
                }

                // 4. Foreground the intended project window and let it settle.
                if (!TargetFinder.BringToForeground(target, _log))
                {
                    return Fail(Codes.ForegroundFailed,
                        "Could not bring the InoProShop project window (pid " + target.Pid + ") to the foreground; foreground is "
                        + TargetFinder.DescribeForeground() + ". No input was sent.", targetPid);
                }
                Thread.Sleep(500);
                if (!TargetFinder.IsStrictTargetForeground(target))
                {
                    return Fail(Codes.ForegroundFailed,
                        "The InoProShop project window lost the foreground before the menu sequence (foreground is "
                        + TargetFinder.DescribeForeground() + "). No input was sent.", targetPid);
                }

                // 5. Menu sequence + file dialog, with at most one retry when clearly safe.
                FileDialogInfo dialog = null;
                string menuCode = null;
                string menuMessage = null;
                bool opened = TryOpenScriptDialog(target, ref dialog, out menuCode, out menuMessage);
                if (!opened)
                {
                    _log.Debug("Menu attempt 1 failed: " + menuCode + " - " + menuMessage);
                    if (menuCode == Codes.DialogNotFound)
                    {
                        DismissMenu(target);
                        Thread.Sleep(300);
                        List<WindowInfo> afterAttempt = TargetFinder.GetVisibleDialogs(target.Pid);
                        if (afterAttempt.Count > 0)
                        {
                            menuCode = Codes.TargetBusy;
                            menuMessage = "InoProShop has a dialog open (" + TargetFinder.DescribeDialogs(afterAttempt)
                                + ") after the menu sequence; refusing to retry or touch it.";
                        }
                        else if (Native.IsWindow(target.Hwnd) && TargetFinder.BringToForeground(target, _log))
                        {
                            Thread.Sleep(350);
                            _log.Debug("Retrying the Tools > Scripting menu sequence once.");
                            opened = TryOpenScriptDialog(target, ref dialog, out menuCode, out menuMessage);
                            if (!opened)
                            {
                                _log.Debug("Menu attempt 2 failed: " + menuCode + " - " + menuMessage);
                                if (menuCode == Codes.DialogNotFound) DismissMenu(target);
                            }
                        }
                    }
                }
                if (!opened)
                {
                    return Fail(menuCode ?? Codes.DialogNotFound, menuMessage ?? "The Execute Script File dialog could not be opened.", targetPid);
                }

                // 6. Enter the prepared script path and submit the dialog.
                string scriptPath = Path.Combine(sessionDir, FileNames.Script);
                string dialogCode;
                string dialogMessage;
                if (!FileDialog.Submit(dialog, scriptPath, _log, out dialogCode, out dialogMessage))
                {
                    return Fail(dialogCode ?? Codes.DialogSubmitFailed, dialogMessage ?? "Failed to submit the script file dialog.", targetPid);
                }
                _log.Debug("Script dialog submitted; waiting for watcher handshake.");

                // 7. Wait for the in-IDE watcher to publish a valid handshake.
                return WaitForReady(req, att, sessionDir, target, targetPid, readyDeadlineMs, effectiveWaitMs);
            }
            catch (Exception ex)
            {
                string message = "Unexpected UI automation error: " + ex.GetType().Name + ": " + ex.Message;
                _log.Error(TextSanitizer.CleanMessage(message, _token));
                return Fail(Codes.AgentError, message, targetPid);
            }
        }

        private TargetWindow ChooseTarget(TargetSearchResult search, AttachRequest req, out string code, out string message)
        {
            code = null;
            message = null;
            if (search == null || search.Candidates.Count == 0)
            {
                code = Codes.TargetNotFound;
                message = "No matching InoProShop window was found. " + (search != null ? search.Diagnostic : "");
                return null;
            }
            if (search.Candidates.Count == 1) return search.Candidates[0];

            IntPtr fg = Native.GetForegroundWindow();
            TargetWindow foregroundMatch = null;
            int foregroundMatches = 0;
            for (int i = 0; i < search.Candidates.Count; i++)
            {
                TargetWindow c = search.Candidates[i];
                if (c.Hwnd == fg || Native.IsChild(c.Hwnd, fg))
                {
                    foregroundMatch = c;
                    foregroundMatches++;
                }
            }
            if (foregroundMatches == 1) return foregroundMatch;

            List<string> described = new List<string>();
            for (int i = 0; i < search.Candidates.Count && i < 6; i++)
            {
                TargetWindow c = search.Candidates[i];
                described.Add("pid " + c.Pid + " [" + TargetFinder.Truncate(c.Title, 120) + "]");
            }
            code = Codes.TargetAmbiguous;
            string candidatesLabel = search.EmptyFallback
                ? "empty InoProShop windows (" + search.Candidates.Count + ") for profile " + (req.ProfileName ?? "")
                : "InoProShop windows (" + search.Candidates.Count + ") matching project " + PathUtil.FileName(req.ProjectFilePath);
            message = "Multiple " + candidatesLabel
                + ": " + string.Join("; ", described.ToArray())
                + ". Bring the intended window to the foreground or close the extra instance, then retry.";
            return null;
        }

        private static void SendAltT()
        {
            Native.keybd_event(Native.VK_MENU, 0, 0, UIntPtr.Zero);
            Thread.Sleep(35);
            Native.keybd_event(Native.VK_T, 0, 0, UIntPtr.Zero);
            Thread.Sleep(45);
            Native.keybd_event(Native.VK_T, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
            Thread.Sleep(35);
            Native.keybd_event(Native.VK_MENU, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        /// <summary>Best-effort Escape to close a menu or submenu we opened, only while the target owns input.</summary>
        private void DismissMenu(TargetWindow target)
        {
            try
            {
                if (target == null || !Native.IsWindow(target.Hwnd)) return;
                for (int i = 0; i < 2; i++)
                {
                    if (!TargetFinder.IsTargetInputContext(target)) return;
                    IntPtr fg = Native.GetForegroundWindow();
                    if (fg != IntPtr.Zero && string.Equals(Native.GetClassName(fg), "#32770", StringComparison.Ordinal)) return;
                    Native.SendKey(Native.VK_ESCAPE, false);
                    Thread.Sleep(180);
                }
            }
            catch (Exception)
            {
                // best effort
            }
        }

        private bool LostForeground(TargetWindow target, string phase, out string code, out string message)
        {
            code = Codes.ForegroundFailed;
            message = "The InoProShop project window lost the foreground while " + phase + " (foreground is "
                + TargetFinder.DescribeForeground() + "). The remaining menu keys were not sent.";
            DismissMenu(target);
            return false;
        }

        /// <summary>
        /// Sends the verified InoProShop 1.10.0.3 menu sequence and waits for the
        /// standard Open dialog. Foreground is re-verified before every key phase; if
        /// it is not the target, the remaining keys are not sent.
        /// </summary>
        private bool TryOpenScriptDialog(TargetWindow target, ref FileDialogInfo dialog, out string code, out string message)
        {
            dialog = null;
            code = null;
            message = null;

            if (!Native.IsWindow(target.Hwnd) || !Native.IsWindowVisible(target.Hwnd))
            {
                code = Codes.TargetNotFound;
                message = "The InoProShop project window closed before the menu sequence.";
                return false;
            }
            List<WindowInfo> before = TargetFinder.GetVisibleDialogs(target.Pid);
            if (before.Count > 0)
            {
                code = Codes.TargetBusy;
                message = "InoProShop has a dialog open (" + TargetFinder.DescribeDialogs(before)
                    + ") before the menu sequence; refusing to send input.";
                return false;
            }
            if (!TargetFinder.IsStrictTargetForeground(target))
            {
                if (!TargetFinder.BringToForeground(target, _log))
                {
                    code = Codes.ForegroundFailed;
                    message = "Could not bring the InoProShop project window (pid " + target.Pid + ") to the foreground before the menu sequence; foreground is "
                        + TargetFinder.DescribeForeground() + ". No input was sent.";
                    return false;
                }
                Thread.Sleep(350);
            }
            if (!TargetFinder.IsStrictTargetForeground(target))
            {
                code = Codes.ForegroundFailed;
                message = "The InoProShop project window is not in the foreground before the menu sequence (foreground is "
                    + TargetFinder.DescribeForeground() + "). No input was sent.";
                return false;
            }
            Thread.Sleep(180);

            // Alt+T opens Tools; the menu opens with its first item selected.
            SendAltT();
            Thread.Sleep(480);
            if (!TargetFinder.IsTargetInputContext(target)) return LostForeground(target, "opening the Tools menu", out code, out message);

            // Down x5: Package Manager, InoPkgManager, Library Repository, Device Repository, InoProShop Tool -> Scripting.
            for (int i = 0; i < 5; i++)
            {
                if (!TargetFinder.IsTargetInputContext(target)) return LostForeground(target, "navigating to Scripting", out code, out message);
                Native.SendKey(Native.VK_DOWN, true);
                Thread.Sleep(85);
            }
            Thread.Sleep(140);
            if (!TargetFinder.IsTargetInputContext(target)) return LostForeground(target, "navigating to Scripting", out code, out message);

            // Right opens the Scripting submenu; Enter chooses its first item, Execute Script File...
            Native.SendKey(Native.VK_RIGHT, true);
            Thread.Sleep(320);
            if (!TargetFinder.IsTargetInputContext(target)) return LostForeground(target, "opening the Scripting submenu", out code, out message);
            Native.SendKey(Native.VK_RETURN, false);

            // Wait for the common file dialog belonging to the target PID.
            long waitStart = Clock.NowMs();
            string unexpected = null;
            while (Clock.NowMs() - waitStart < DialogWaitMs)
            {
                List<WindowInfo> dialogs = TargetFinder.GetVisibleDialogs(target.Pid);
                FileDialogInfo found = FileDialog.Resolve(dialogs, target.Pid, true);
                if (found != null)
                {
                    dialog = found;
                    return true;
                }
                if (dialogs.Count > 0)
                {
                    // A dialog that is not our file dialog (or is not ready yet): give it a
                    // short moment to enable its controls, then treat it as an unexpected dialog.
                    FileDialogInfo pending = FileDialog.Resolve(dialogs, target.Pid, false);
                    if (pending == null)
                    {
                        if (unexpected == null) unexpected = TargetFinder.DescribeDialogs(dialogs);
                        if (Clock.NowMs() - waitStart >= 1000)
                        {
                            code = Codes.DialogNotFound;
                            message = "The Execute Script File dialog did not appear; InoProShop showed a different dialog (" + unexpected
                                + "). It was not touched.";
                            return false;
                        }
                    }
                }
                Thread.Sleep(100);
            }
            code = Codes.DialogNotFound;
            message = "The Execute Script File dialog did not appear within " + (DialogWaitMs / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + " s after Tools > Scripting > Execute Script File (Alt+T, Down x5, Right, Enter)."
                + (unexpected != null ? " Unexpected dialog: " + unexpected + "." : "");
            return false;
        }

        private AutomationOutcome WaitForReady(AttachRequest req, AttachmentInfo att, string sessionDir, TargetWindow target,
            int? targetPid, long readyDeadlineMs, long effectiveWaitMs)
        {
            long waitStart = Clock.NowMs();
            string lastSummary = "no watcher handshake observed yet";
            long dialogFirstSeen = 0;
            string dialogText = null;
            string dialogTitles = null;

            while (true)
            {
                ReadyEvaluation eval = Readiness.Evaluate(sessionDir, req.SessionId, att);
                if (eval.Ready)
                {
                    _log.Debug("Watcher handshake ready: " + eval.Summary);
                    return Success("Watcher ready (pid " + eval.WatcherPid + "); session.json and ready.signal match the prepared session.", targetPid);
                }
                lastSummary = eval.Summary;

                if (target != null && (!Native.IsWindow(target.Hwnd) || !Native.IsWindowVisible(target.Hwnd)))
                {
                    return Fail(Codes.ScriptFailed,
                        "The InoProShop project window closed before the watcher became ready. Last handshake state: " + lastSummary + ".", targetPid);
                }

                List<WindowInfo> dialogs = target == null ? new List<WindowInfo>() : TargetFinder.GetVisibleDialogs(target.Pid);
                long now = Clock.NowMs();
                if (dialogs.Count > 0)
                {
                    if (dialogFirstSeen == 0)
                    {
                        dialogFirstSeen = now;
                        dialogTitles = TargetFinder.DescribeDialogs(dialogs);
                        dialogText = FileDialog.TryReadDialogText(dialogs[0].Hwnd, _token);
                        _log.Debug("Dialog observed while waiting for the watcher: " + dialogTitles
                            + (dialogText.Length > 0 ? " text=[" + dialogText + "]" : ""));
                    }
                    if (now - dialogFirstSeen >= ErrorDialogGraceMs)
                    {
                        return Fail(Codes.ScriptFailed,
                            "The attach script did not complete: InoProShop shows a dialog (" + (dialogTitles ?? TargetFinder.DescribeDialogs(dialogs)) + ")"
                            + (dialogText != null && dialogText.Length > 0 ? ": " + dialogText : "")
                            + ". The watcher handshake was not observed. Last handshake state: " + lastSummary + ".", targetPid);
                    }
                }
                else
                {
                    dialogFirstSeen = 0;
                    dialogText = null;
                    dialogTitles = null;
                }

                if (now >= readyDeadlineMs)
                {
                    long elapsed = Math.Max(0, now - waitStart);
                    string msg = "Timed out after " + elapsed + " ms waiting for the watcher handshake (wait budget " + effectiveWaitMs
                        + " ms). Last handshake state: " + lastSummary + ".";
                    if (dialogs.Count > 0) msg += " InoProShop dialog: " + TargetFinder.DescribeDialogs(dialogs) + ".";
                    return Fail(Codes.Timeout, msg, targetPid);
                }
                long remaining = readyDeadlineMs - now;
                Thread.Sleep((int)Math.Max(20, Math.Min(150, remaining)));
            }
        }
    }
}
