# Zero-click attach to an already-open InoProShop

`--auto-attach` removes the manual **Tools → Scripting → Execute Script File** step for an IDE that the user opened by hand. The MCP server still prepares exactly the same verified bootstrap as the manual workflow; a small C# agent triggers that prepared script in the target window and waits until the watcher handshake is valid.

Manual attachment remains available and unchanged when `--auto-attach` is not enabled. Russian version: [AUTO_ATTACH.ru.md](AUTO_ATTACH.ru.md).

## Architecture

```
MCP (Node, stdio)
  │  prepare attachment.json + attach-watcher.py (unchanged, verified bootstrap)
  │  write <sessionDir>\auto-attach.request.json
  ▼
InoProShopAttachAgent.exe (elevated, one-shot or resident)
  │  validate request against attachment.json
  │  find the already-open InoProShop window for exe + project
  │  activate window, Tools → Scripting → Execute Script File…
  │  put the prepared attach-watcher.py path into the file dialog
  ▼
InoProShop (already open, untouched by MCP launch code)
  └─ attach-watcher.py installs the watcher and publishes session.json/ready.signal
  ▲
  │  agent verifies the handshake and writes auto-attach.result.json
MCP waits for the result, attaches, and verifies the project path as before
```

The agent is **not** an InoProShop plug-in and does not require the CODESYS Automation Platform SDK. It is an external Windows UI-automation helper.

## Requirements

- Windows 10/11 with an interactive, unlocked desktop. UI automation cannot work in session 0, a service, a locked desktop, or a headless RDP session.
- InoProShop and the exact Profile already configured for MCP.
- InoProShop is running as administrator. On the tested installation it always starts elevated. The attach agent must run at the same or higher integrity; otherwise Windows UIPI blocks UI input. The agent reports `elevation_required` rather than pretending to attach.
- For building from source: the .NET Framework 4.x C# compiler (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), included with Windows 10/11. No NuGet packages or separate .NET SDK are required. The built agent runs on the .NET Framework 4.8 that ships with Windows.

## Build

```powershell
npm ci --ignore-scripts
npm run build          # TypeScript + Python scripts + dist/attach-agent/InoProShopAttachAgent.exe
# or only the agent:
npm run build:agent
npm run test:agent     # exe self-test
```

The executable is placed at `dist/attach-agent/InoProShopAttachAgent.exe`. The source lives in [tools/InoProShopAttachAgent](../tools/InoProShopAttachAgent/).

## Enable zero-click attach

Add `--auto-attach` to the existing attach-only configuration; `--attach-existing` is required:

```json
{
  "mcpServers": {
    "inoproshop": {
      "command": "node",
      "args": [
        "D:/path/to/inoproshop-mcp/dist/bin.js",
        "--codesys-path", "C:/path/to/InoProShop.exe",
        "--codesys-profile", "YOUR_EXACT_INOPROSHOP_PROFILE",
        "--workspace", "D:/PLC/Workspace",
        "--mode", "persistent",
        "--attach-existing",
        "--read-only",
        "--auto-attach"
      ]
    }
  }
}
```

Optional flags:

| Flag | Default | Meaning |
|---|---|---|
| `--attach-agent <path>` | `dist/attach-agent/InoProShopAttachAgent.exe` | Agent executable (or a `.js`/`.cjs` test double) |
| `--attach-timeout <ms>` | `30000` | Time allowed for triggering the script and waiting for the watcher handshake; minimum 1000 |

A ready example is [config/mcp.auto-attach.example.json](../config/mcp.auto-attach.example.json).

### Elevation: choose one

**A. Resident agent (recommended when MCP runs as a normal user).** Start the agent once as administrator and leave it running:

```powershell
Start-Process -FilePath "D:\path\to\inoproshop-mcp\dist\attach-agent\InoProShopAttachAgent.exe" `
  -Verb RunAs -ArgumentList @("run")
```

The agent writes a heartbeat to `%TEMP%\inoproshop-mcp-v1\auto-attach\agent.json`. MCP detects it and sends each attach request through that resident agent, so MCP/VS Code/DSH do not need to be elevated and no UAC prompt appears per attach. The agent can be started by a scheduled task at logon ("Run with highest privileges") if you want zero setup action after a reboot.

**B. Elevated MCP.** Start the MCP host (VS Code, DSH, terminal) as administrator. No resident agent is needed: for each request MCP spawns `InoProShopAttachAgent.exe handle ...`, which inherits administrator rights, triggers the menu, reports the result and exits.

If neither is true, the agent runs at medium integrity, detects that the target IDE is elevated and returns `elevation_required`. The tool response includes the manual `scriptPath` fallback; no project is opened, switched or saved.

For a non-default session root, pass the same `--session-root <dir>` to the resident agent (or set `INOPROSHOP_MCP_SESSION_ROOT` in its environment as well as in MCP's).

## Workflow

With InoProShop already open (with the target project or empty on the Start Page) and the agent available:

1. Call `connect_to_open_project` with `projectFilePath`.
2. If no watcher exists, MCP prepares the verified attach script and writes `auto-attach.request.json`.
3. The resident agent (or a one-shot agent when MCP is elevated) validates the request against `attachment.json`, then invokes the menu command for the prepared script.
4. The agent waits for the watcher's `session.json`/`ready.signal`; MCP then attaches and verifies the primary project path. On success the same `connect_to_open_project` call returns `state: "connected", verified: true` — no manual click or script selection.
5. If InoProShop is empty, the request targets the empty main window (whose title equals the configured profile). The attach script permits an empty IDE, and `connect_to_open_project` opens the requested project through the installed watcher before the final verification; the response carries `openedFromEmpty: true`. A different already-open project is never switched automatically: use `switch_project` with `confirm=true`.
6. `prepare_existing_session` can be used separately: with `--auto-attach` it prepares and triggers the agent, reports `autoAttach`, and leaves `attach_codesys` to verify and connect.

If auto-attach fails, the response has `state: "auto_attach_failed"` and the manual fallback: run the returned `scriptPath` once in the target IDE, then call `connect_to_open_project` or `attach_codesys` again. The prepared attachment is not overwritten or discarded. `--auto-attach` can be omitted to keep the purely manual flow.

The agent briefly takes foreground focus to use the menu. Do not use the target IDE while an attach is being triggered. The agent never launches, closes, saves or switches a project; when the IDE is empty, MCP opens the requested project through the installed watcher after the handshake.

## What the agent verifies

Before any UI action, the agent checks:

- the request belongs to a real `<sessionRoot>\<24-hex-sessionId>` directory;
- `attachment.json` exists, has a non-empty token, and its `identity`, `projectFilePath`, `codesysPath` and `version` agree with the request;
- `scriptPath` is exactly `<sessionDir>\attach-watcher.py` and is a real file (no arbitrary script path is accepted);
- the request has not expired;
- the target process executable matches `codesysPath`;
- the target window title contains the requested project filename (or full project path). If no such window exists, one empty InoProShop main window whose title equals the configured profile name is accepted as the fallback target. If several candidates match, the foreground one is used only if it is unambiguous; otherwise the agent fails with `target_ambiguous`;
- its integrity is at least the target process's integrity (`elevation_required` otherwise);
- no modal dialog belonging to the target is already open (`target_busy`).

After clicking Open, success is reported only when `session.json` and `ready.signal` agree with the prepared `attachment.json` (identity, token, version, live PID). The attach script itself still checks the current process executable and requires either no primary project (empty IDE) or the requested project as primary; it refuses a duplicate watcher.

Automation is tested against **InoProShop 1.10.0.3 / CODESYS 3.5 SP11, English UI**. The menu sequence (Alt+T → Down ×5 → Right → Enter) depends on the InoProShop Tools menu order. A different OEM version or a customized menu may require updating the sequence; the manual flow remains the fallback. The file dialog is located by Windows common-dialog control IDs (Edit 1148, Open button 1), not by its localized title.

## Files and result codes

Session files (under the existing session directory):

- `auto-attach.request.json` — written by MCP after preparing the attachment; removed by the agent after handling.
- `auto-attach.claimed` — short-lived claim file that prevents duplicate handling.
- `auto-attach.result.json` — structured agent result. MCP waits for a result with the same request id; stale results are ignored.

Agent log and heartbeat:

- `<sessionRoot>\auto-attach\agent.json` — resident heartbeat (pid, version, protocol, sessionRoot, elevated, timestamps).
- `<sessionRoot>\auto-attach\agent.log` — best-effort diagnostics; tokens and script contents are not logged.

Result `code` values:

| Code | Meaning |
|---|---|
| `attached` | Watcher handshake verified; ready to attach |
| `elevation_required` | Target InoProShop runs with higher integrity than the agent |
| `target_not_found` / `target_ambiguous` | No matching window or more than one candidate |
| `target_busy` | A modal dialog belonging to the target is open |
| `foreground_failed` | Target window could not be made foreground safely |
| `dialog_not_found` / `dialog_submit_failed` | Execute Script File dialog did not open or did not accept the file |
| `script_failed` / `timeout` | Script did not publish a valid handshake in time |
| `invalid_request` | Prepared-session validation failed; no UI action taken |
| `non_interactive` | Agent is not running on an interactive desktop |
| MCP-side: `agent_not_configured`, `agent_not_found`, `agent_busy`, `agent_spawn_failed`, `agent_exited`, `agent_timeout`, `agent_invalid_result`, `agent_error`, `ready_not_observed` | Agent missing, busy, exited, timed out, or reported success without a verifiable handshake |

## Agent CLI

```text
InoProShopAttachAgent.exe run [--session-root DIR] [--poll-ms N] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe handle [--session-root DIR] [--session-dir DIR] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe status [--session-root DIR]
InoProShopAttachAgent.exe self-test
InoProShopAttachAgent.exe --version
```

- `run` (default) is the resident agent; one instance per session root (named mutex).
- `handle` processes at most one prepared request and exits. MCP uses it when no resident heartbeat exists.
- A missing pending request exits with code 3 and writes no result.
- The agent never elevates itself and never requests UAC; elevation is supplied by the caller (resident started as administrator or MCP started as administrator).
- The resident agent uses each request's deadline (MCP sets it to `--attach-timeout` + 5 s); an explicit `--timeout` passed to `run` caps that wait. The one-shot `handle` agent defaults to 30 s and is passed MCP's `--attach-timeout`.

## Verified scenario (2026-12-27)

In the development environment, the end-to-end scenario was executed against a live **InoProShop 1.10.0.3 / CODESYS 3.5 SP11** instance with a copy of the Demo project opened manually:

- Running MCP from a normal process with no elevated agent produced `state: "auto_attach_failed"`, `code: "elevation_required"` in ~0.25 s; no UI input was sent and the manual fallback remained available.
- With the resident agent started elevated, `connect_to_open_project` with `--auto-attach` returned `state: "connected"`, `verified: true`; the agent reported `attached` in ~3.4 s (8.5 s for the complete MCP call), including opening the menu, submitting the script, and verifying the watcher handshake.
- The follow-up `get_all_pou_code` read succeeded on the attached watcher. The project file hash and timestamp were unchanged after the read-only session.
- The C# agent's offline self-test passed 169/169 checks.

This validates the resident elevated-agent mode. The one-shot mode was validated for argument/spawn, failure handling, readiness checks and the medium-integrity `elevation_required` case in automated tests; the same UI automation is used for both modes.

## Limitations and safety notes

- This is **UI automation**, not a supported CODESYS API. It depends on the tested InoProShop version/menu; a vendor update may break it. It should be treated as an optional convenience, never as the only way to attach.
- It requires an interactive desktop and briefly changes foreground focus. It must not be used from a service, scheduled background session without desktop access, or while the target window is in use.
- It does not alter `--read-only`, ownership, project backups or the prepare/attach verification. The agent only triggers the already-prepared verified script; it does not accept arbitrary script content.
- `--auto-attach` is opt-in and requires `--attach-existing`; no other mode changes behavior.
- On an OEM build without the Execute Script File menu, or with a customized menu, use the manual workflow. Failure leaves the prepared attachment valid for manual execution.
