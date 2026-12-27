using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace InoProShopAttachAgent
{
    internal static class Program
    {
        public static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch (Exception)
            {
                // No console (hidden spawn); logging to agent.log still works.
            }
            try
            {
                AgentOptions options;
                bool help;
                bool version;
                string error;
                if (!ParseArgs(args, out options, out help, out version, out error))
                {
                    Console.Error.WriteLine("error: " + error);
                    Console.Error.WriteLine();
                    Console.Error.WriteLine("Run \"" + AgentInfo.ProductName + ".exe --help\" for usage.");
                    return 2;
                }
                if (help)
                {
                    PrintHelp();
                    return 0;
                }
                if (version)
                {
                    Console.Out.WriteLine(AgentInfo.ProductName + " " + AgentInfo.Version);
                    return 0;
                }
                switch (options.Command)
                {
                    case Commands.Run:
                        return Resident.Run(options);
                    case Commands.Handle:
                        return OneShot.Run(options);
                    case Commands.Status:
                        return StatusCommand.Run(options);
                    case Commands.SelfTest:
                        return SelfTest.Run();
                    default:
                        Console.Error.WriteLine("error: unknown command: " + options.Command);
                        return 2;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    Console.Error.WriteLine("error: unexpected agent failure: " + ex.GetType().Name + ": " + ex.Message);
                }
                catch (Exception)
                {
                    // nothing else can be done
                }
                return 1;
            }
        }

        internal static bool ParseArgs(string[] args, out AgentOptions options, out bool help, out bool version, out string error)
        {
            options = new AgentOptions();
            help = false;
            version = false;
            error = null;
            string command = null;
            string sessionRootArg = null;
            string sessionDirArg = null;
            int pollMs = 200;
            int timeoutMs = Timing.DefaultHandleTimeoutMs;
            bool timeoutSpecified = false;
            bool verbose = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i] ?? "";
                if (arg == "--help" || arg == "-h" || arg == "/?" || arg == "help")
                {
                    help = true;
                    continue;
                }
                if (arg == "--version")
                {
                    version = true;
                    continue;
                }
                if (arg == "--verbose")
                {
                    verbose = true;
                    continue;
                }
                string name = arg;
                string inlineValue = null;
                if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    int eq = arg.IndexOf('=');
                    if (eq > 2)
                    {
                        name = arg.Substring(0, eq);
                        inlineValue = arg.Substring(eq + 1);
                    }
                }
                if (name == "--session-root" || name == "--session-dir" || name == "--poll-ms" || name == "--timeout")
                {
                    string value = inlineValue;
                    if (value == null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            error = "Option " + name + " requires a value.";
                            return false;
                        }
                        value = args[++i];
                        if (value == null) value = "";
                    }
                    if (name == "--session-root")
                    {
                        sessionRootArg = value;
                    }
                    else if (name == "--session-dir")
                    {
                        sessionDirArg = value;
                    }
                    else if (name == "--poll-ms")
                    {
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pollMs) || pollMs < 20 || pollMs > 60000)
                        {
                            error = "--poll-ms must be an integer between 20 and 60000 (milliseconds).";
                            return false;
                        }
                    }
                    else
                    {
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out timeoutMs) || timeoutMs < 1 || timeoutMs > 3600000)
                        {
                            error = "--timeout must be an integer between 1 and 3600000 (milliseconds).";
                            return false;
                        }
                        timeoutSpecified = true;
                    }
                    continue;
                }
                if (arg.StartsWith("-", StringComparison.Ordinal))
                {
                    error = "Unknown option: " + arg;
                    return false;
                }
                if (command == null)
                {
                    if (arg == Commands.Run || arg == Commands.Handle || arg == Commands.Status || arg == Commands.SelfTest)
                    {
                        command = arg;
                        continue;
                    }
                    error = "Unknown command: " + arg;
                    return false;
                }
                error = "Unexpected argument: " + arg;
                return false;
            }

            if (help || version) return true;

            options.Command = command ?? Commands.Run;
            options.Verbose = verbose;
            options.PollMs = pollMs;
            options.TimeoutMs = timeoutMs;
            options.TimeoutSpecified = timeoutSpecified;

            if (options.Command != Commands.Handle && sessionDirArg != null)
            {
                error = "--session-dir is only valid with the handle command.";
                return false;
            }

            // Session root: --session-root > INOPROSHOP_MCP_SESSION_ROOT > %TEMP%\inoproshop-mcp-v1
            string rootRaw = sessionRootArg;
            if (rootRaw == null || rootRaw.Trim().Length == 0)
            {
                string env = Environment.GetEnvironmentVariable("INOPROSHOP_MCP_SESSION_ROOT");
                if (env != null && env.Trim().Length > 0) rootRaw = env.Trim();
            }
            if (rootRaw == null || rootRaw.Trim().Length == 0)
            {
                try
                {
                    rootRaw = Path.Combine(Path.GetTempPath(), "inoproshop-mcp-v1");
                }
                catch (Exception)
                {
                    rootRaw = "";
                }
            }
            string root = PathUtil.Normalize(rootRaw);
            if (root.Length == 0)
            {
                error = "Cannot resolve the session root directory" + (rootRaw != null && rootRaw.Length > 0 ? " from \"" + rootRaw + "\"" : "") + ".";
                return false;
            }
            if (sessionRootArg != null && !PathUtil.IsRooted(sessionRootArg) && rootRaw == sessionRootArg)
            {
                // Relative --session-root is resolved against the current directory; that is allowed.
            }
            options.SessionRoot = root;

            if (sessionDirArg != null)
            {
                string dir = PathUtil.Normalize(sessionDirArg);
                if (dir.Length == 0)
                {
                    error = "--session-dir is not a valid path.";
                    return false;
                }
                options.SessionDir = dir;
            }
            return true;
        }

        private static void PrintHelp()
        {
            Console.Out.WriteLine(AgentInfo.ProductName + " " + AgentInfo.Version + " - zero-click attach helper for an already-open InoProShop IDE");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Usage:");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe [run] [--session-root DIR] [--poll-ms N] [--timeout MS] [--verbose]");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe handle [--session-root DIR] [--session-dir DIR] [--timeout MS] [--verbose]");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe status [--session-root DIR] [--verbose]");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe self-test");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe --version");
            Console.Out.WriteLine("  InoProShopAttachAgent.exe --help");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Commands:");
            Console.Out.WriteLine("  run       Resident agent (default command). Watches <sessionRoot> for auto-attach requests,");
            Console.Out.WriteLine("            refreshes auto-attach\\agent.json every second and handles requests one at a time.");
            Console.Out.WriteLine("            Start it as administrator (elevated) when InoProShop runs elevated; otherwise");
            Console.Out.WriteLine("            requests against an elevated IDE are answered with elevation_required.");
            Console.Out.WriteLine("  handle    One-shot agent: process at most one pending request (or the request in --session-dir).");
            Console.Out.WriteLine("            Spawned by MCP when no fresh resident heartbeat exists. Run elevated when needed.");
            Console.Out.WriteLine("  status    Read-only summary: resident heartbeat and mutex, prepared sessions, watcher state.");
            Console.Out.WriteLine("  self-test Offline tests (JSON, path rules, request validation, result protocol, claim logic).");
            Console.Out.WriteLine("            Does not touch the GUI or InoProShop.");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Options:");
            Console.Out.WriteLine("  --session-root DIR  Session root. Default: INOPROSHOP_MCP_SESSION_ROOT if non-empty,");
            Console.Out.WriteLine("                      otherwise %TEMP%\\inoproshop-mcp-v1.");
            Console.Out.WriteLine("  --session-dir DIR   Session directory for handle; must be <sessionRoot>\\<24 lowercase hex>.");
            Console.Out.WriteLine("  --poll-ms N         Resident scan interval in ms (20..60000, default 200).");
            Console.Out.WriteLine("  --timeout MS        handle: maximum wait for the watcher handshake (default 30000).");
            Console.Out.WriteLine("                      run: optional explicit cap for the per-request wait; without it the resident");
            Console.Out.WriteLine("                      follows the request deadline (up to " + Timing.ResidentMaxWaitMs + " ms).");
            Console.Out.WriteLine("  --verbose           Extra diagnostics on stdout and in auto-attach\\agent.log.");
            Console.Out.WriteLine("  --version           Print version and exit.");
            Console.Out.WriteLine("  --help              Print this help and exit.");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Behaviour:");
            Console.Out.WriteLine("  The agent validates auto-attach.request.json against attachment.json, finds the already-open");
            Console.Out.WriteLine("  InoProShop window for the requested executable and project, checks integrity levels (UIPI),");
            Console.Out.WriteLine("  then triggers Tools > Scripting > Execute Script File... for the prepared");
            Console.Out.WriteLine("  <sessionDir>\\attach-watcher.py only. It never launches InoProShop, never saves or edits the");
            Console.Out.WriteLine("  project, never runs arbitrary scripts and never touches unrelated dialogs.");
            Console.Out.WriteLine("  Results are written atomically to <sessionDir>\\auto-attach.result.json; the request is then");
            Console.Out.WriteLine("  removed. The session token never appears in results, logs or console output.");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Exit codes (handle): 0 = result written; 1 = fatal failure; 2 = usage error;");
            Console.Out.WriteLine("                    3 = no pending request (no result written).");
            Console.Out.WriteLine("Exit codes (run):    0 = stopped gracefully; 1 = startup failure;");
            Console.Out.WriteLine("                    " + Resident.ExitAlreadyRunning + " = a resident agent already runs for this root.");
        }
    }
}
