using System;
using System.Collections.Generic;
using System.IO;

namespace InoProShopAttachAgent
{
    /// <summary>
    /// One-shot mode: processes at most one pending request and exits.
    /// Exit codes: 0 = a result was written; 1 = fatal/unexpected failure (no result);
    /// 2 = usage error; 3 = no pending request (nothing written).
    /// </summary>
    internal static class OneShot
    {
        public const int ExitOk = 0;
        public const int ExitFatal = 1;
        public const int ExitUsage = 2;
        public const int ExitNoPending = 3;

        public static int Run(AgentOptions opt)
        {
            string root = opt.SessionRoot;
            Logger log = new Logger(root, opt.Verbose, true);
            SessionProcessor processor = new SessionProcessor(opt, root, log, false);
            try
            {
                if (!string.IsNullOrEmpty(opt.SessionDir))
                {
                    string dir;
                    string shapeError;
                    if (!PathUtil.IsValidSessionDir(root, opt.SessionDir, out dir, out shapeError))
                    {
                        Console.Error.WriteLine("error: invalid --session-dir: " + shapeError);
                        return ExitUsage;
                    }
                    if (PathUtil.IsExistingReparsePoint(dir))
                    {
                        Console.Error.WriteLine("error: --session-dir must not be a symbolic link or reparse point.");
                        return ExitUsage;
                    }
                    if (!Directory.Exists(dir))
                    {
                        Console.Out.WriteLine("No pending attach request (session directory does not exist).");
                        return ExitNoPending;
                    }
                    ProcessResult result = processor.Process(dir);
                    return MapResult(result, log);
                }

                List<string> dirs = SessionScanner.Scan(root);
                for (int i = 0; i < dirs.Count; i++)
                {
                    string dir = dirs[i];
                    if (!File.Exists(Path.Combine(dir, FileNames.Request))) continue;
                    ProcessResult result = processor.Process(dir);
                    if (result == ProcessResult.ResultWritten) return ExitOk;
                    if (result == ProcessResult.Fatal) return ExitFatal;
                    // NoRequest / AlreadyClaimed / AlreadyComplete: keep looking for
                    // another session that has a processable pending request.
                }
                Console.Out.WriteLine("No pending attach request.");
                return ExitNoPending;
            }
            catch (Exception ex)
            {
                string message = "Unexpected failure in handle: " + ex.GetType().Name + ": " + ex.Message;
                log.Error(message);
                Console.Error.WriteLine("error: " + message);
                return ExitFatal;
            }
        }

        private static int MapResult(ProcessResult result, Logger log)
        {
            switch (result)
            {
                case ProcessResult.ResultWritten:
                    return ExitOk;
                case ProcessResult.Fatal:
                    return ExitFatal;
                case ProcessResult.AlreadyClaimed:
                    Console.Out.WriteLine("The pending attach request is already claimed by another agent; nothing was processed.");
                    return ExitNoPending;
                case ProcessResult.AlreadyComplete:
                    Console.Out.WriteLine("A result for the pending request already exists; nothing was processed.");
                    return ExitNoPending;
                default:
                    Console.Out.WriteLine("No pending attach request.");
                    return ExitNoPending;
            }
        }
    }
}
