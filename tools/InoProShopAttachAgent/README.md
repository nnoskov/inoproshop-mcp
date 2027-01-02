# InoProShopAttachAgent

Standalone C# (.NET Framework 4.x, no NuGet, no SDK) Windows helper that gives MCP a
zero-click attach to an **already-open** InoProShop IDE. It watches for an auto-attach
request, validates it against the prepared attachment, finds the IDE window for the
requested executable and project (or an empty Start Page window matching the configured
profile), triggers **Tools → Scripting → Execute Script File…** for the prepared
`attach-watcher.py`, and waits until the in-IDE watcher publishes a valid handshake.

The agent never launches InoProShop, never opens or switches a project, never saves or
edits it, never runs arbitrary scripts and never touches unrelated dialogs. It only opens
the one prepared script at `<sessionDir>\attach-watcher.py`; the script itself re-verifies
the executable and accepts either an empty IDE or the requested primary project, refusing
duplicate bootstrap. It does **not** embed the watcher or any project logic. After the
watcher is installed in an empty IDE, MCP opens the requested project through it.

For the MCP-side flow and user-facing configuration see
[`docs/AUTO_ATTACH.md`](../../docs/AUTO_ATTACH.md).

## Build

```powershell
node tools/build-agent.cjs      # or: npm run build:agent
```

- Compiles every `tools/InoProShopAttachAgent/*.cs` file with the .NET Framework 4.x
  `csc.exe` (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, fallback to the
  32-bit Framework directory, override with `INOPROSHOP_CSC`).
- References only framework assemblies: `System.dll`, `System.Core.dll`,
  `System.Web.Extensions.dll` (`JavaScriptSerializer`, part of .NET Framework).
- Output: `dist/attach-agent/InoProShopAttachAgent.exe`. The script creates the output
  directory, prints the output path and exits non-zero on any failure (missing csc,
  missing framework assembly, compiler error).
- The source is C# 5 compatible (the compiler is the one shipped with .NET Framework
  4.x). No packages, no runtime install, no app manifest; the process runs `asInvoker`
  and **never elevates itself or shows a UAC prompt**.

Verify the build without touching the GUI or the IDE:

```powershell
dist\attach-agent\InoProShopAttachAgent.exe self-test    # exit 0 on success
node tools/test-agent.cjs                                # same self-test from a temp copy
```

`self-test` is fully offline: JSON round-trip/escaping with non-ASCII paths, path
normalization and case-insensitive comparison, session-id/session-directory rules,
token redaction, project-title matching, request validation acceptance and ~40 rejection
cases using a temp fixture, claim/result/cleanup behaviour, watcher handshake
validation, timing policy, result serialization and atomic file writes. It uses
`%TEMP%\inoproshop-attach-agent-selftest-*` and falls back to the executable directory
if `%TEMP%` is not writable; the fixture is removed afterwards. It never opens a window
or calls InoProShop.

## Admin requirement (important)

InoProShop 1.10.0.3 normally starts **elevated (High integrity)**. Windows UIPI blocks
synthetic input and window messages from a lower-integrity process to a higher-integrity
window, so the agent must run at the same or higher integrity than InoProShop.

- **Resident mode (recommended when MCP runs as a normal user):** start the agent once as
  administrator and leave it running. MCP sees its fresh heartbeat and writes each attach
  request for the resident to process; MCP/VS Code/DSH stay unelevated.
- **One-shot mode:** when MCP itself runs elevated, MCP spawns `handle` per request and
  the child inherits administrator rights.
- **Neither:** the agent finds the target and reads its integrity, then returns
  `elevation_required` without sending any input. It never attempts to bypass UIPI.
  The MCP response keeps the prepared attachment and exposes the manual `scriptPath`
  fallback.
- If the target integrity cannot be read at all, the agent returns `agent_error` and does
  not send input (it does not guess that input would be allowed).
- `elevated` in the result/heartbeat means "the agent process token has High (0x3000) or
  higher integrity". A High agent may drive a Medium target: UIPI only blocks
  lower-to-higher input.

Start the resident as administrator (for example `Start-Process ... -Verb RunAs
-ArgumentList @("run")`, a shortcut, or a logon scheduled task with "Run with highest
privileges"). A resident started without elevation is still useful for diagnostics but
will report `elevation_required` for an elevated IDE.

## CLI

```text
InoProShopAttachAgent.exe [run] [--session-root DIR] [--poll-ms N] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe handle [--session-root DIR] [--session-dir DIR] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe status [--session-root DIR] [--verbose]
InoProShopAttachAgent.exe self-test
InoProShopAttachAgent.exe --version
InoProShopAttachAgent.exe --help
```

Default command is `run`. `--session-root DIR` overrides
`INOPROSHOP_MCP_SESSION_ROOT`; if neither is set the root is
`%TEMP%\inoproshop-mcp-v1`. Relative paths are resolved against the current directory.
`--option=value` is accepted as well as `--option value`.

### `run` — resident agent

- Background console process; MCP spawns it hidden or the user starts it as
  administrator. It creates the session root / `auto-attach` directory if needed.
- **Single instance per session root** using the named mutex
  `Local\InoProShopAttachAgent-<hash of normalized root>`; a second resident for the same
  root prints an error and exits with code **4**. Different roots may run side by side.
- Writes and refreshes `<sessionRoot>\auto-attach\agent.json` every second (atomic write)
  and removes it on graceful exit. Only `run` writes/refreshes/removes the heartbeat;
  `handle` never does. `status` is read-only.
- Scans the root for session directories matching `^[a-f0-9]{24}$` (skipping reparse
  points), processes pending requests **sequentially**, and continues after per-request
  failures or unexpected exceptions.
- Heartbeat shape:
  `{"protocol":1,"version":"1.0.0","pid":<pid>,"startedAt":<ms>,"heartbeatAt":<ms>,"sessionRoot":"<abs>","elevated":<bool>}`.
- Ctrl+C / Ctrl+Break sets the stop flag, lets the current request finish, removes the
  heartbeat, releases the mutex and exits 0. A hard kill leaves a stale heartbeat; MCP
  ignores it because the pid is dead and the next resident simply overwrites it (an
  abandoned mutex is recovered on startup).
- `--verbose` adds debug lines (target window, integrity, wait budget, handshake
  summary) to stdout and the log.

**Resident timeout policy.** MCP sets `request.deadline = createdAt + attachTimeoutMs +
5000` and waits up to `attachTimeoutMs + 8000` for the result. Therefore the resident
must not cut the wait short with a fixed 30 s default:

- resident **without** an explicit `--timeout`: wait budget = `max(0, deadline - now at
  validation)`, capped at **10 minutes** (`600000 ms`). The result (success, failure or
  `timeout`) is written no later than the request deadline (plus the few ms needed to
  serialize it).
- resident **with** an explicit `--timeout MS` on the `run` command line: the budget is
  additionally capped by that value, i.e. `min(MS, max(0, deadline - now))`.
- `handle` (one-shot): `min(--timeout, max(0, deadline - now))`; `--timeout` defaults to
  **30000 ms**. MCP spawns `handle ... --timeout <attachTimeoutMs>`, so the one-shot
  result is normally written within `attachTimeoutMs` of processing start.
- The budget starts when the request is validated; UI actions consume it. If the
  deadline is already reached, the agent returns `timeout` immediately after the
  remaining checks; it never keeps waiting past the request deadline.

Set `--timeout` on the resident only if you deliberately want a shorter cap than the
MCP timeout; with the default `--attach-timeout 30000` the deadline-following mode is
what makes the resident work for any MCP timeout up to ~10 minutes.

### `handle` — one-shot agent

Processes **at most one** pending request and exits.

- With `--session-dir DIR`: handles exactly that directory (must be a direct
  `<sessionRoot>\<24 lowercase hex>` child, not a reparse point; otherwise usage error
  exit 2). If the directory or request is missing, nothing is written and exit is 3.
- Without `--session-dir`: scans the root for a pending request and handles the first
  processable one.
- Exit codes: **0** = a result was written (including `failed` results such as
  `invalid_request`, `target_not_found`, `elevation_required`, `script_failed`,
  `timeout`); **1** = fatal failure (no result, e.g. result file could not be written,
  unexpected crash); **2** = usage error / invalid `--session-dir`; **3** = no pending
  request (none exists, already claimed by another agent, an equivalent result already
  exists, or the directory/request is absent) — **no result is written**.
- A one-shot run never writes the heartbeat. It may create `auto-attach\agent.log` and
  the `auto-attach` directory for logging (best effort).

### `status`

Read-only summary, never writes files or prints tokens: session root, heartbeat
(pid, version, elevated, timestamps, age, root match), resident state (heartbeat
freshness + liveness + whether the per-root mutex is held; handles an elevated resident
via access-denied = held), then each session directory with project file name,
attachment state, watcher handshake state (`ready(pid N)` / `not-ready`), and presence of
request / claim / result. `--verbose` also prints the full session directory path.
Exit code 0 even when the root is missing. Access-denied when inspecting an elevated
resident's mutex/heartbeat is reported as running/held rather than failing.

### `--version`, `--help`, `self-test`

`--version` prints `InoProShopAttachAgent 1.0.0`. `--help` prints the full usage.
`self-test` prints one `PASS`/`FAIL` line per check, a summary and exits 0 only if all
checks pass. `-h`, `/?` and the `help` command are aliases.

## Protocol (integer protocol = 1)

All JSON files are UTF-8 **without BOM**, flat objects. The MCP side lives in
`src/auto-attach.ts`; this section documents the agent's exact interpretation.

### Request — `<sessionDir>\auto-attach.request.json` (written by MCP)

```json
{
  "protocol": 1,
  "requestId": "<uuid>",
  "sessionId": "<24 lowercase hex>",
  "ipcDir": "<abs sessionDir>",
  "projectFilePath": "<abs>",
  "codesysPath": "<abs>",
  "profileName": "<profile>",
  "scriptPath": "<abs sessionDir>\\attach-watcher.py",
  "createdAt": 1767000000000,
  "deadline": 1767000035000
}
```

### Result — `<sessionDir>\auto-attach.result.json` (written by the agent)

```json
{
  "protocol": 1,
  "requestId": "<same uuid>",
  "status": "attached",
  "code": "attached",
  "message": "human-readable, never contains the token",
  "agentPid": 1234,
  "targetPid": 5678,
  "elevated": true,
  "startedAt": 1767000000000,
  "finishedAt": 1767000003369,
  "durationMs": 3369
}
```

- `status` is `attached` only when `code == "attached"`; every other code is `failed`.
- `targetPid` is the matched InoProShop PID, or `null` if no single target was chosen
  (invalid request, non-interactive, `target_not_found`, `target_ambiguous`, or an
  unexpected agent error before target selection). `elevation_required`,
  `target_busy`, `foreground_failed`, `dialog_not_found`, `dialog_submit_failed`,
  `script_failed`, `timeout` and `attached` report the matched target PID.
- `agentPid` is the agent process that handled the request (resident PID in resident
  mode, one-shot PID in `handle` mode).
- `elevated` is the agent's own integrity level (High or above).
- `startedAt` is taken when the request handling begins (after the request was seen),
  `finishedAt` when the result is serialized, `durationMs = finishedAt - startedAt`.
- Any `requestId` present as a string in the request is echoed in the result even when
  the request is otherwise invalid (for MCP correlation). If the request is unparseable,
  is not a JSON object, or has a non-string/missing `requestId`, the result carries
  `requestId: ""`.
- The result is written atomically (`.tmp` + replace/move, retried briefly if a reader
  holds the destination). Then the request is deleted, then the claim is deleted.

### Codes

| Code | Meaning |
|---|---|
| `attached` | Watcher handshake verified in `session.json` + `ready.signal`. |
| `elevation_required` | Target runs at higher integrity than the agent (UIPI); no input sent. |
| `target_not_found` | No visible main window of `codesysPath` with a title matching the project or an empty InoProShop profile window. |
| `target_ambiguous` | Several matching windows and the foreground one is not uniquely identifiable. |
| `target_busy` | A modal dialog (`#32770`) belonging to the target is already open (or appeared during the menu sequence); no input was sent into it. |
| `foreground_failed` | Target could not be made foreground, or lost foreground before/during the menu sequence; remaining keys were not sent. |
| `dialog_not_found` | Execute Script File dialog did not appear within 4.5 s on both attempts (including one safe retry) or a different dialog appeared. |
| `dialog_submit_failed` | File name edit read-back mismatch, Open click failed, or the dialog did not close within 5 s. |
| `script_failed` | After submitting the script, a new modal dialog from the target persisted for ~1.2 s without a valid handshake, or the target project window closed. |
| `timeout` | Wait budget elapsed without a valid handshake and without a persistent error dialog. |
| `invalid_request` | Any request/attachment/script validation failure, expired request, or unreadable/unparseable request. No UI action. |
| `non_interactive` | `Environment.UserInteractive` is false (service/session 0/headless). No target lookup or UI action. |
| `agent_error` | Unexpected exception, or target/agent integrity level could not be read. |
| `no_pending_request` | Defined by the protocol; the agent does not write a result file for an absent request (exit 3 instead). |

`message` is single-line, bounded and token-redacted; it never includes the session
token. Dialog text is read only for diagnostics and is omitted entirely if it contains
the token (otherwise redacted and truncated). Log and status never print attachment
content or tokens.

### Heartbeat — `<sessionRoot>\auto-attach\agent.json` (only `run`)

```json
{"protocol":1,"version":"1.0.0","pid":1234,"startedAt":1767000000000,"heartbeatAt":1767000001000,"sessionRoot":"D:\\Temp\\inoproshop-mcp-v1","elevated":true}
```

Refreshed every ~1 s. MCP treats it as ready only when protocol = 1, the pid is alive,
`sessionRoot` matches and `heartbeatAt` is fresh (10 s window).

### Validation before any UI action

The agent refuses (`invalid_request`, no UI) unless all of the following hold:

1. `protocol == 1`; `requestId` is a non-empty GUID string (≤ 64 chars); `deadline` is a
   number in the future (`deadline > now`; an already-expired request is
   `invalid_request`, not `timeout`).
2. The session directory is a direct child of the session root named exactly 24
   lowercase hex chars matching `request.sessionId` (`Ordinal`), is not a reparse point,
   and `request.ipcDir` normalizes (case-insensitively, trailing separators aside) to
   that directory.
3. `request.projectFilePath`, `request.codesysPath`, `request.scriptPath` are absolute,
   non-empty strings and `request.profileName` is non-empty.
4. `attachment.json` exists, is ≤ 256 KiB, is valid UTF-8 JSON object; `identity ==
   sessionId`; `token` is a non-empty string (≤ 512 chars); `version` is non-empty;
   `projectFilePath` and `codesysPath` are absolute and normalize equal
   (case-insensitively) to the request's; `workspaceDir` is an absolute non-empty path;
   `profileName` is non-empty. (The attachment's token and version are used for the
   handshake; values are compared, never printed.)
5. `scriptPath` normalizes to exactly `<sessionDir>\attach-watcher.py` (any other path,
   including traversal outside the session, is refused); the file exists, is a regular
   file and is not a symlink/reparse point. Only that prepared script is ever opened in
   the dialog.

Path comparison is `Path.GetFullPath` (resolving `.`/`..`, `/` and trailing separators)
followed by case-insensitive ordinal comparison. Session-id and token comparisons are
case-sensitive.

### Claim, result reuse and cleanup

- An existing `auto-attach.claimed` makes the agent skip the request: no result, no
  request deletion, claim untouched (the other agent owns it). Claims are created with
  `FileMode.CreateNew` and contain the requestId (or `invalid` for unparseable requests).
- The claim is also the single-flight guard between a resident and a concurrent
  `handle`; the MCP side refuses to write a new request while a claim is fresh.
- If `auto-attach.result.json` already carries `protocol: 1` and the same non-empty
  `requestId`, the agent removes the leftover request and skips without any UI action or
  result overwrite. A result for a different requestId is stale and is replaced.
- After a terminal result is written, the request is removed; the claim is removed in a
  `finally` block. Leftover requests whose result could not be removed are cleaned on
  the next pass, and a retry never re-runs UI for an already-completed requestId.
- If the result cannot be written, the request is left in place and `handle` exits 1
  (resident logs and continues); the claim is removed so the next pass can retry.

## UI automation (tested on InoProShop 1.10.0.3 / CODESYS 3.5 SP11, English UI)

This is UI automation, not a supported CODESYS API. It depends on the tested menu
order; another OEM/version or a customized menu may require updating the sequence (the
manual workflow remains the fallback). Verified against a real elevated InoProShop
1.10.0.3 by the integration test, and against a mock native-menu IDE for the offline
paths.

1. **Target discovery.** Enumerates top-level windows; for each visible window with a
   non-empty title that is not a dialog (`#32770`), resolves the owning process image
   with `QueryFullProcessImageNameW` (`PROCESS_QUERY_LIMITED_INFORMATION`, works across
   integrity levels; falls back to `Process.MainModule`) and requires the normalized full
   path to equal `request.codesysPath`. The window title must contain the full project
   path or the project file name **with file-name boundaries** (so `foo.project` matches
   `...\foo.project - InoProShop(...)`, `foo.project* - ...`, and filename-only titles,
   but not `bar-foo.project`, `foo.projectbackup` or `foo.project.~u`). If no window matches
   the project, a visible window whose trimmed title equals `request.profileName` (for
   example `InoProShop(V1.10.0.3)`) is accepted as the empty-IDE fallback. Any other title
   is never chosen. No match → `target_not_found` with a diagnostic listing same-exe
   windows for other projects (the agent never launches the IDE). Several candidates →
   the foreground window (or its ancestor) is chosen only when unambiguous; otherwise
   `target_ambiguous` listing PIDs and titles. Dialog windows are never candidates;
   `#32768` popup menus are only tolerated as the target's own input context during the
   key sequence.
2. **Already-ready shortcut.** If `session.json` + `ready.signal` already validate
   against `attachment.json` and the watcher PID equals the matched target PID, the
   agent returns `attached` without touching the keyboard or focus (idempotent and safe
   against duplicate bootstrap).
3. **Integrity.** Reads its own and the target's token integrity level. Target RID >
   self RID → `elevation_required` (no input). Unreadable target integrity →
   `agent_error`. `Environment.UserInteractive == false` → `non_interactive` before any
   target lookup. Non-elevated agents can still discover an elevated target and report
   `elevation_required`.
4. **Busy check.** Any visible `#32770` dialog belonging to the target before the
   sequence → `target_busy`; the agent never types into an unknown dialog. The check is
   repeated before the menu sequence and before the safe retry.
5. **Foreground.** Minimized → `ShowWindow(SW_RESTORE)`. `SetForegroundWindow` with
   fallbacks: attach input to the current foreground thread and the target thread,
   an Alt tap trick, a momentary topmost toggle, `SwitchToThisWindow`. The result is
   verified with `GetForegroundWindow` (must be the target or its child). Failure →
   `foreground_failed` and no keys are sent. After success the agent waits ~500 ms.
6. **Menu sequence** (all synthetic input in the agent process; no PowerShell, no
   SendKeys): Alt+T (`keybd_event`: VK_MENU down, T down/up, VK_MENU up) → wait 480 ms →
   Down ×5 (extended keys, 85 ms apart) → wait 140 ms → Right → wait 320 ms → Enter.
   Before every phase the foreground must still be the target main window, its child
   or its own menu popup (`#32768`); otherwise the remaining keys are not sent and the
   result is `foreground_failed` (best-effort Escape to dismiss our menu, only while
   the target owns input). Menu item order assumed: Package Manager…, InoPkgManager,
   Library Repository…, Device Repository…, InoProShop Tool, **Scripting** (submenu:
   **Execute Script File…**, Scripting Help).
7. **File dialog.** Polls up to 4.5 s for a visible top-level `#32770` owned by the
   target PID that has a visible+enabled file-name Edit under control ID **1148**
   (nested under ComboBoxEx32/ComboBox; discovered by recursive child enumeration and
   ancestor control IDs) and a visible+enabled Button with control ID **1** (Open;
   localized text may differ). The title is never used for identification. A different
   dialog appearing instead is not touched and leads to `dialog_not_found` (after a
   short grace in case our dialog is still enabling its controls). One safe retry of
   the whole menu sequence happens only when attempt 1 ended with `dialog_not_found`,
   no dialog of the target is open after Escape, and the target window still exists
   and can be foregrounded.
8. **Submit.** Sets the Edit text with `SendMessage(WM_SETTEXT)` (Unicode, cross-process
   marshalled) to the normalized `<sessionDir>\attach-watcher.py`, waits and verifies it
   with `WM_GETTEXT` read-back (retried once). Then `PostMessage(OpenButton, BM_CLICK)`
   (posted so a modal error cannot block the agent) and polls up to 5 s for the dialog
   to close. Read-back mismatch, failed click or a dialog that stays open →
   `dialog_submit_failed`; the agent then tries to close only its own file dialog
   (`WM_CLOSE`, then `IDCANCEL`) so the IDE is not left blocked.
9. **Wait for ready.** Polls `session.json` and `ready.signal` every ~150 ms until the
   wait budget/deadline. Success requires all of: `session.attached == true`,
   `session.identity == sessionId`, `session.version == attachment.version`,
   `session.token == attachment.token`, `ready.sessionToken == attachment.token`,
   `ready.version == attachment.version`, `ready.pid == session.pid`, `session.pid` is a
   positive alive process (`OpenProcess`/`GetExitCodeProcess`; access denied means
   alive), and no `terminate.signal`. Token values are compared in memory; mismatch is
   reported only as booleans in the last observed state. Success → `attached`.
   - A visible `#32770` of the target that persists ~1.2 s without a handshake →
     `script_failed` with the dialog title and its text (omitted if it contains the
     token, otherwise redacted/truncated).
   - Target project window closed → `script_failed`.
   - Budget exhausted → `timeout` with last handshake state (existence/`attached`/
     match booleans/pid/alive/terminate flag, never tokens) and any dialog titles.
10. **Never** clicks project dialogs, never saves, never closes the IDE, never presses
    keys into a window that is not the target project window. Focus is briefly taken
    during the menu/dialog steps, which is inherent to the approach.

## Files and logging

Under `<sessionDir>`: `auto-attach.request.json` (MCP → agent),
`auto-attach.claimed` (short-lived, agent), `auto-attach.result.json` (agent → MCP),
`attachment.json`, `attach-watcher.py`, `session.json`, `ready.signal`,
`terminate.signal` (MCP/prepared watcher). The agent only reads the last five except for
`session.json`/`ready.signal` written by the in-IDE watcher.

Under `<sessionRoot>\auto-attach\`: `agent.json` (heartbeat, only `run`) and `agent.log`
(appended by `run` and `handle`; `status` and `self-test` never write files).
Log lines look like
`2026-12-27T20:21:52.020Z [INFO] pid=15832 message` (UTC timestamp, level, agent pid;
one line per entry; UTF-8). The log records startup parameters, validation outcomes,
the chosen target window, integrity levels with `--verbose`, the wait budget, per-request
results and unexpected errors. It never records the session token or attachment content;
dialog text is omitted if it contains the token. Logging is best effort and never fails
a request.

## Source layout

| File | Role |
|---|---|
| `Program.cs` | CLI parsing, help/version, dispatch. |
| `Models.cs` | Protocol constants/codes, request/attachment/result/heartbeat models, timing policy. |
| `Json.cs` | `JavaScriptSerializer`-based parsing, numeric/bool/string accessors, JSON escaping. |
| `Native.cs` | Win32 P/Invoke (user32/kernel32/advapi32), window/control enumeration helpers. |
| `TargetFinder.cs` | Top-level window enumeration, exe/title matching, dialogs, foreground bring/verify. |
| `FileDialog.cs` | Control-ID based Open dialog discovery, WM_SETTEXT/WM_GETTEXT, BM_CLICK, close handling, dialog text (redacted). |
| `Readiness.cs` | `session.json`/`ready.signal` handshake validation mirroring MCP `attach()`. |
| `Integrity.cs` | Token integrity level (mandatory label RID) for self and target. |
| `Automation.cs` | The UI flow and outcome mapping (target → pre-ready → integrity → busy → focus → menu → dialog → submit → wait ready). |
| `RequestValidator.cs` | All `invalid_request` checks before any UI action. |
| `SessionProcessor.cs` | Claim, existing-result reuse, validation, automation call, result write, request/claim cleanup. |
| `Resident.cs` | Resident loop, per-root mutex, heartbeat publisher, session scanner. |
| `OneShot.cs` | `handle` scan/session-dir selection and exit codes. |
| `StatusCommand.cs` | Read-only `status` output. |
| `PathUtil.cs`, `Support.cs`, `Storage.cs`, `Logger.cs` | Path rules, clock/process liveness/redaction, atomic file/claim helpers, logging. |
| `SelfTest.cs` | Offline self-test. |

## Risks / limitations

- Menu order, menu mnemonics (Alt+T), the Scripting submenu's first item and the
  standard Open dialog control IDs are version/UI-language dependent. Verified on
  InoProShop 1.10.0.3 English UI; update `Automation.TryOpenScriptDialog` /
  `FileDialog` for other builds. Manual attachment remains the fallback.
- UI automation needs an unlocked, interactive desktop. It cannot run from session 0,
  a service, a locked desktop or a headless RDP session (`non_interactive`).
- Window-title matching is the only identity signal available before the script runs;
  the prepared attach script independently verifies the current executable and accepts
  either an empty IDE or the requested primary project, refusing duplicates. A project
  whose title lacks the file name (customized title) will not be matched.
- InoProShop must already be open, either on the prepared project or empty on the Start
  Page. The agent itself never opens or switches projects; MCP opens the target through
  the installed watcher after attaching to an empty IDE.
- The agent never elevates itself. Without an elevated resident or elevated MCP,
  an elevated IDE yields `elevation_required` by design.
- Known limitation of the protocol: an unparseable/malformed request cannot be
  correlated to MCP's `requestId` (result `requestId: ""`), so MCP will report its own
  timeout/exit code rather than `invalid_request`; the agent still records
  `invalid_request` in the result and log for diagnostics.
- A permission problem writing to the session root (e.g. a sandbox that restricts the
  agent executable to the workspace) prevents heartbeat/claim/result writes: resident
  fails at startup or skips unclaimable sessions, `handle` exits 1 for an unwritable
  claim/result. In such environments point MCP and the agent at the same writable
  `--session-root` or run the agent outside the restricted sandbox / elevated.
- On abrupt termination (power loss, kill -9 equivalent, closing the console) the
  heartbeat may remain until it ages out (MCP requires fresh ≤ 10 s and a live pid) and
  a claim may remain; MCP removes a stale claim only when it is older than 120 s.
