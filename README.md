# InoProShop MCP Improved 1.4.0

**English** | [Русский](README.ru.md)

[![GitHub release](https://img.shields.io/github/release/nnoskov/inoproshop-mcp.svg)](https://github.com/nnoskov/inoproshop-mcp/releases)
[![InoProShop V1.10.0.3](https://img.shields.io/badge/InoProShop-V1.10.0.3%20by%20Inovance-0099F2)](docs/INOPROSHOP_V1.10.0.3.md)
[![License](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
![GitHub last commit](https://img.shields.io/github/last-commit/nnoskov/inoproshop-mcp)

## Core Operating Principles

### Built-in PLC Reverse-Engineering Prompt

In a client that supports MCP Prompts, select **PLC Project Reverse Engineering and Offline HTML**. The protocol name is `analyze_plc_project`; it can be discovered via `prompts/list` and retrieved via `prompts/get`. The optional `projectFilePath` parameter points to an already open project.

The prompt guides the client from session verification and task/source scanning to cross-checking the process flow and FB state transitions, after which an offline-openable `index.html` is created in the client's workspace. Invoking the prompt returns only analysis instructions. Creating files requires a client capable of writing files. To connect to the current IDE, use the read-only configuration described below.

- Resident UI + file-based IPC; MCP initialization does not wait for a cold IDE start.
- A session is jointly identified by the exe, Profile, workspace, and a fixed protocol namespace; only one MCP service can own a session. After an upgrade, the service still looks for the original session and, upon detecting an active Watcher from an old version, refuses to open a new IDE.
- All tools run sequentially. A command timeout only means the result is unknown: it is not treated as cancellation and does not trigger an automatic retry; after checking via `get_command_status`, unlock the session with `recover_session`.
- Project paths are restricted to the `--workspace` directory; for existing parent directories, the real path is resolved, blocking escapes via `..` and junction directories.
- Before an existing project file is modified, a backup is created on disk; the audit log does not record code, passwords, or tool results.
- `set_pou_code` supports optimistic locking with `expectedHash` and read-back verification after writing; if editing or saving fails, both the declaration and implementation are rolled back.
- A compilation result must include structured diagnostics; both `fatal` and `error` return failure, and a result with no diagnostics or an unknown severity level is also considered failed.
- Scripts containing Chinese text consistently use UTF-8. Template parameters are substituted in a single pass only: text such as `{UPDATE_IMPL}` in ST is not replaced a second time.
- Online tools are not registered by default; arbitrary IronPython is not registered by default either.

## Requirements

- Windows 10/11
- Node.js 18 or newer
- InoProShop installed with the exact Profile name (the current validation target is Inovance InoProShop V1.10.0.3; see [InoProShop V1.10.0.3 notes](docs/INOPROSHOP_V1.10.0.3.md))
- For optional zero-click attach to a manually opened IDE: an interactive desktop, InoProShop running as administrator, and either the resident attach agent started as administrator or MCP itself started as administrator; see [Zero-click attach](docs/AUTO_ATTACH.md)
- For building from source: the .NET Framework 4.x C# compiler included with Windows 10/11 (used for the small attach agent)
- Online tools have been validated with an Inovance AM521 controller; when using a different InoProShop or controller version, validate them on your own test setup

The project no longer includes built-in, potentially incorrect InoProShop versions or installation paths. You must explicitly specify `--codesys-path`, `--codesys-profile`, and `--workspace`.

## Installation and Build

```powershell
npm ci --ignore-scripts
npm run check
```

`npm run check` first checks and builds the current source code, including `dist/attach-agent/InoProShopAttachAgent.exe`, then runs the Node/stdio tests, the attach agent's self-test and the Python fault-injection tests so that stdio tests do not accidentally use a stale `dist`. The tests do not launch InoProShop.

GitHub's "Download ZIP" is an unencrypted source archive and does not include the built `dist` artifacts. After extracting it, run `npm ci --ignore-scripts` and `npm run build` in the repository directory, then point your configuration to `dist/bin.js`; you can also use a package from Releases that includes `dist`.

## MCP Configuration

Copy [config/mcp.example.json](config/mcp.example.json) to `.mcp.json` in the project root and replace the three absolute paths and the actual Profile:

```json
{
  "mcpServers": {
    "inoproshop": {
      "command": "node",
      "args": [
        "D:/path/to/inoproshop-mcp/dist/bin.js",
        "--codesys-path", "C:/path/to/InoProShop.exe",
        "--codesys-profile", "Your actual Profile",
        "--workspace", "D:/PLC/Workspace"
      ]
    }
  }
}
```

You can verify the connection in your MCP client: the `inoproshop` server should appear in the list of available MCP servers (in clients that support the `/mcp` command, inside a session). When using a project-level `.mcp.json` for the first time, you may be asked to confirm trust in this service.

Common launch options:

| Option | Behavior |
|---|---|
| `--no-auto-launch` | MCP connects first; then explicitly call `launch_codesys` or attach to an already open IDE |
| `--attach-existing` | Attach to an existing IDE only; auto-launch is disabled, and `launch_codesys` is also prohibited from opening a new IDE. When used with `--read-only`, the `open_project` tool is not registered |
| `--auto-attach` | With `--attach-existing`: after preparing the bootstrap, the C# agent automatically invokes **Tools → Scripting → Execute Script File** for the prepared script and waits for the watcher. Requires the agent/MCP to have administrator rights; see [Zero-click attach](docs/AUTO_ATTACH.md) |
| `--attach-agent <path>` | Attach agent executable; default `dist/attach-agent/InoProShopAttachAgent.exe` |
| `--attach-timeout 30000` | Time allowed for auto-attach and watcher readiness, minimum 1000 ms |
| `--read-only` | Checks, explicit launch/opening of a project, recovery confirmation for completed requests; the project is not saved on exit |
| `--enable-online` | Registers tools for connecting to the PLC, reading, writing, downloading, starting/stopping, and monitoring |
| `--enable-python` | Registers `eval_python`; for trusted development environments only |
| `--export-root <dir>` | Registers `export_project_sources` and allows ST sources to be written to `<dir>/<project name>/`; the directory may be outside `--workspace` |
| `--mode headless` | Launches a UI-less instance for each command; project context is not preserved. Read tools that require the current project refuse before starting the process and suggest switching to resident mode |
| `--no-keep-alive` | In non-read-only mode, saves the project and stops the watcher on exit; in read-only mode, this save is ignored |
| `--timeout 60000` | Default timeout for a command result, minimum 1000 ms |

Do not run multiple MCP services simultaneously for the same exe/Profile/workspace. The service rejects the second instance using an ownership file and does not terminate the IDE the user is working with.

## Recommended Workflow

### Selecting a Project Template

When creating projects for any Inovance PLC model, read [General template selection and root controller verification](docs/PROJECT_CREATION.md); the [AM600 example](docs/AM600_PROJECT_CREATION.md) is just one particular case. Always specify a template matching the model in `create_project`; `list_project_templates` discovers project templates in the workspace's `.templates` directory.

### Connecting to an Already Open IDE (Project or Empty Start Page)

Start the service with `--mode persistent --attach-existing --read-only`, and make sure the workspace covers the target project directory. Add `--auto-attach` to remove the manual script-execution step ([details and administrator setup](docs/AUTO_ATTACH.md)):

1. Call `connect_to_open_project`, passing the `projectFilePath` of the target project. MCP finds a reusable session and verifies the actual project path in the IDE. If InoProShop is open with no project (Start Page), the auto-attach agent installs the watcher in that empty window and the same call opens the target project in the IDE (`openedFromEmpty: true`).
2. With `--auto-attach` and an available administrator-level agent, MCP prepares the bootstrap, the agent triggers **Execute Script File** for it, and the same call can proceed to `verified: true` with no manual clicks. The agent must be started as administrator (resident `run` mode) or MCP itself must be started as administrator (one-shot mode); otherwise the result contains `auto_attach_failed` / `elevation_required` and the manual fallback. Without `--auto-attach`, or if auto-attach fails, run the returned `scriptPath` once in the target IDE and call `connect_to_open_project` again. While the same IDE session remains valid, you can reconnect directly after restarting MCP.
3. Once `verified: true` is returned, read the current project using `get_project_structure`, `get_pou_code`, or `get_all_pou_code`, including unsaved edits. `get_session_status` lets you check connection status separately.
4. For graphical function blocks, inspect the returned `coverage`, graphical networks, and embedded ST snippets. If export fails, the read result is marked with the reason the data is missing.

An empty InoProShop main window is recognized by the configured profile title (for example `InoProShop(V1.10.0.3)`). The attach script permits an empty IDE, `connect_to_open_project` opens the requested project through the installed watcher, and the final verification proves that the target is primary. If a different project is already open, the call refuses instead of switching it; use `switch_project` with `confirm=true`. When the previous IDE process is dead, a stale attachment is replaced for the newly requested project after unresolved commands are checked.

Every time the MCP server starts, it cleans up previous sessions in the `%TEMP%\inoproshop-mcp-v1` directory: sessions with a dead owner (dead PID), sessions without an owner file, stale archives, and orphaned owner locks are removed. Sessions belonging to a live MCP server process are retained to avoid breaking exclusive ownership; after the server restarts, old stuck sessions are removed and a connection creates a new session. For test isolation and non-standard installations, the root can be overridden with the `INOPROSHOP_MCP_SESSION_ROOT` environment variable.

`--mode headless` cannot read another already-open window: each call launches a separate process, so calling `open_project` before read tools does not preserve context. Use the connection workflow described above. Generated connection scripts, session records, and project read results are local files and should not be committed to the tool's repository.

### Exporting Sources to ST

Start the service with `--export-root <directory>`. The `export_project_sources` tool reads the currently open project (including unsaved edits, without modifying or saving it) and creates:

- `<directory>/<project name>/` — a directory mirroring the project structure with `.st` files for each object (declaration and implementation);
- `<object>.graphical.json` next to the `.st` file — raw data of graphical bodies that cannot be represented as ST;
- `_export-manifest.json` — mapping of object paths to files, hashes, and the `coverage.complete` flag.

Repeated exports overwrite previously exported files and delete files that are stale according to the manifest; files not listed in the manifest are not deleted. `--export-root` also works with `--read-only`, since the project is not modified; writing is allowed only inside the specified directory.

### Launching a Project via MCP

1. `get_codesys_status` — verify that the watcher is ready.
2. `open_project` — explicitly open a project in the workspace.
3. `get_project_structure` — control the output size using `maxDepth` and `maxNodes`.
4. `get_pou_code` — retrieve the declaration, implementation, and `hash`.
5. `set_pou_code` — pass the `hash` from the previous step as `expectedHash`; the service creates a backup, writes, reads back, and saves.
6. `compile_project` — consider it successful only when structured diagnostics confirm the absence of fatal/error.
7. Call `get_pou_code` or `get_all_pou_code` again — verify the final content.

If a command times out:

1. Do not repeat the original command.
2. Call `get_command_status`.
3. If the status is `completed`, verify the returned result and the project; after confirming, call `recover_session` with the parameter `{ "acknowledge": true }`.
4. If the status remains `unknown`, check the project and execution state in the IDE, then decide whether to restart the service.

Restarting the service does not reset the unknown state and does not re-execute the request. If the result file could not be created, you must manually verify the project and whether the request was executed; `recover_session` does not allow forcibly unlocking an unknown result.

## Upgrading from 1.0 to 1.1

To load Node-side improvements, simply replace the MCP files and restart the MCP service; an old Watcher already running in the IDE is not hot-replaced. The new service recognizes an old-version Watcher and refuses to take it over, while retaining the status-checking capability. First resolve any unfinished results, save and close the IDE owned by the old MCP according to your site procedure, then call `launch_codesys` to load the new Watcher. Do not manually delete `uncertain.json` and do not resend unfinished commands.

## Structured Results

All tools preserve the original `content` text and additionally provide `structuredContent`: `schemaVersion`, `ok`, `tool`, `requestId`, `result`, and on error also `error.message`. Here `requestId` is the tool-call audit ID; the IPC request ID for a timed-out request is in `result.requestId` of the `get_command_status` response.

```javascript
const response = await client.callTool({name: 'search_code', arguments: args});
if (response.isError) throw new Error(response.structuredContent.error.message);
const data = response.structuredContent.result;
// data.hits, count, truncated, complete, read_errors, skipped_graphical
```

`complete=false` in search results means matches were truncated, graphical languages were not covered, or reading a node failed with an error; in this case, zero matches does not prove that no references exist in the project. If traversal fails during a full code read, an explicit error is returned — it is no longer silently ignored.

## Online Tool Semantics

Online tools are registered only when `--enable-online` is specified.

- `connect_to_device` uses **only** `OnlineChangeOption.Keep`: it connects to the existing application without an online change and without downloading. Fallback to `Try`/`Force` is prohibited. If the CODESYS/InoProShop build does not provide `Keep` (for example, InoProShop 1.10.x provides only `Never`/`Try`/`Force`), the tool fails with `SAFE_LOGIN_UNAVAILABLE`, without calling `login` or changing the device address.
- `write_variable` calls `write_prepared_values()` and writes only once; if other prepared values are detected, it refuses to execute and never degrades to forcing variables.
- `download_to_device` defaults to `online_change`, which corresponds to the official `OnlineChangeOption.Force` (force an online change only; fail if it is not possible).
- `mode=full` corresponds to the official `OnlineChangeOption.Never` (online change is prohibited; a full download is performed with the PLC application stopped and replaced) and requires `confirmFullDownload=true`.
- A failed online change is not automatically promoted to a full download; the download tool does not overwrite the boot application along the way.
- Downloading to the PLC is performed only by the dedicated `download_to_device` tool with an explicitly selected mode; `connect_to_device` downloads nothing.
- `monitor_variables` blocks the UI main thread for no more than 1 second per call; the client should perform long-running monitoring through a series of calls.

Writing values online, downloading, starting, and stopping affect the real controller. Validation was performed with an Inovance AM521 controller; before applying these operations to production equipment, run tests on the target test setup according to [VALIDATION.md](VALIDATION.md).

If login to InoProShop 1.10.x hangs (the IDE stops responding and the command remains in the `running`/`unknown` state), do not repeat the call in the same session: restart the IDE/session and first check the actual PLC state. A practical workaround for this environment is to perform a controlled full download with the PLC stopped (for example, via `download_to_device` with `mode='full'` and `confirmFullDownload=true`, or manually in the IDE), then return to the working project. Use this path only with the consent of the equipment owner.

## Combined Tools

By default, tools are available for projects, POUs, DUTs/GVLs, libraries, device configuration, compilation, archiving, task configuration, status, and recovery. The improved version adds or replaces the following key interfaces:

- `connect_to_open_project`: attaches the watcher to the open InoProShop window (a project window or an empty Start Page) and opens the requested project when the IDE is empty; refuses to switch a different open project (use `switch_project`).
- `get_project_structure`: a structured object tree with limits on depth and number of nodes.
- `get_pou_code`: reads by exact path and returns a SHA-256 hash.
- `move_object`: rejects system nodes, target objects with the same name, and moves into an object's own subtree.
- `get_device_params`: structured reading of connector host parameters; an explicit error when unsupported.
- `get_task_config`: returns the original period value together with its unit, without assuming it is always microseconds.
- `create_task`, `set_task_config`: work only with cyclic tasks and verify by reading back; on failure, they delete the new task or restore the previous fields.
- `set_task_pous`: replaces a task's ordered POU call list (adds, removes, reorders calls), verifies readback and preserves interval/priority. Call nodes are removed directly because `ScriptPouObjectList.remove()` is a silent no-op in InoProShop.
- `switch_project`: with `confirm=true`, saves and closes the current project, opens the target project in the same IDE and rebinds the watcher attachment; use it instead of `open_project` when another project is already open.
- `get_capabilities`: returns the tools and safety toggles actually registered in the current run.

The full list is returned by `get_capabilities`. Successful tool registration means that MCP provides the interface. Project validation was performed with InoProShop and an Inovance AM521 controller; for other SP versions and device descriptors, verify compatibility separately.

## Choosing Between the Two Source Versions

The resident version from the RAR is suitable as the primary architecture: it has full source code, an interactive UI, and online tools plus library/device tools. The single-file GitHub version starts and terminates an InoProShop process on every tool call; it is suitable for simple offline tasks but is weaker in speed, project locking, and handling unsaved state. The improved version retains the resident architecture and borrows task configuration, object moving, project structure, individual POU reading, and device parameter reading from the single-file version; arbitrary `probe_api/customCode` from the GitHub version were not ported, because `eval_python` is behind a separate toggle and disabled by default.

## Known Limitations

- Python templates are syntax-checked and unit-tested with Python 3; this is not full proof of compatibility with IronPython 2.7/SP11.
- A project backup on disk cannot capture all IDE state not yet saved to disk; `set_pou_code` has an additional object-level rollback in memory.
- The reflection compatibility layer for CODESYS's private `_executor` depends on the vendor's core implementation; it has been validated with an Inovance AM521 controller and requires separate validation for other versions.
- Device descriptors and EtherCAT/PDO/I/O mapping capabilities depend on the device package; in such cases, tools fail with an error and do not treat API unavailability as success.
- `shutdown_codesys` saves the project and stops the watcher, but does not force-terminate or automatically close the IDE.

## Validation

**Development and testing:** The project is developed and tested using DeepSeek Harness and DeepSeek models. Validation was performed with an Inovance AM521 controller.

Version 1.1 passed TypeScript, stdio protocol, and fault-injection tests; using IronPython 2.7.7 bundled with the locally installed InoProShop, Chinese-text search, full reads, and Watcher execution were verified. Tests were also conducted with an Inovance AM521 controller. For details, see [VALIDATION.md](VALIDATION.md).

## License and Origin

This tool demonstrates a stdio MCP service and is intended solely for Inovance InoProShop. It is based on the user-supplied source code of the resident version and incorporates valuable capabilities from the single-file version [LIMIT-LMT](https://github.com/LIMIT-LMT/InoProShop_LIMIT_MCP) for reading projects, moving objects, and configuring tasks. The new version fixes issues that previously caused false positives, redundant operations, or difficulties when upgrading the system during operation.

The project continues to be distributed under the MIT License. Information about third-party sources and changes is in [NOTICE.md](NOTICE.md).


## Public Preview and Known Limitations

This repository is a maintained derivative work and does not claim authorship of the original projects. Original attribution is retained in LICENSE and NOTICE.md. Vendor tools and SDKs are not redistributed.

The latest installed target-selection fixes pass 70 Python tests. Validation was performed with an Inovance AM521 controller. Development and testing use DeepSeek Harness and DeepSeek models. Separate unfinished fix drafts for mutation operations are not included here.

Known issues under review:
- Textual symbol renaming may affect string literals and miss references that differ in case.
- Device parameter writers and I/O mapping need stricter handling of readback mismatches.
- Headless timeout uncertainty is not persisted across server restarts.

Use offline copies for evaluation. The unresolved scenarios listed above are not claimed to be validated for production use.
