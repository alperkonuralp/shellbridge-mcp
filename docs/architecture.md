# Architecture

Three projects (.NET 10, Native AOT, official `ModelContextProtocol` SDK): a shared library and one entry-point executable per OS. The OS split happens at compile time, so each binary contains only its own platform code.

```
src/
  ShellBridge.Core/      shared library: jobs, output capping, audit, config, MCP tools, models, ShellPlatform abstraction
  ShellBridge.Windows/   win-x64 entry point (shellbridge.exe): WindowsPlatform, PowerShellScript
  ShellBridge.Linux/     linux-x64 entry point (shellbridge): LinuxPlatform
tests/
  ShellBridge.Core.Tests/     shared logic (caps, config, JSON)
  ShellBridge.Windows.Tests/  platform contract tests on the Windows platform
  ShellBridge.Linux.Tests/    platform contract tests on the Linux platform
  Shared/                     test helpers and the platform contract, compiled into the platform test projects
```

The result:

```
Claude Desktop
  ├─ stdio ─> shellbridge.exe (win-x64)            tools: pwsh, job_*
  └─ stdio ─> wsl.exe -d Ubuntu-24.04 -e /home/<user>/.local/bin/shellbridge (linux-x64)
                                                    tools: wsl_bash, job_*
```

`wsl.exe` passes stdin/stdout through unchanged, so the WSL instance runs natively in Linux and never reaches across the boundary (and vice versa).

## Shared code (`src/ShellBridge.Core`)

| Area | Responsibility |
|---|---|
| `ShellBridgeApp.cs` | Flags (`--version`, `--list-tools`, `--help`), wiring, stdio MCP host; each entry point passes in its platform. Logging is off unless `SHELLBRIDGE_LOG_LEVEL` is set, and goes to stderr. |
| `Tools/ToolFactory.cs` | Builds the MCP tools and their model-steering descriptions; audits every call; honors disabled tools. |
| `Core/` | `CommandRunner` (sync execution, timeout, output pumps), `TailBuffer`/`TextCap` (tail-keeping caps), JSON source-generation context (AOT-safe). |
| `Jobs/` | `JobStore` (on-disk layout), `JobManager` (start/status/output/wait/stop, cursors, regex, retention), `JobJanitor` (periodic cleanup and deadline enforcement). |
| `Config/` | Env > `config.json` > defaults. |
| `Audit/` | JSONL audit log with rotation. |

## OS-specific code

`ShellPlatform` (in Core, `Platform/`) is the abstraction. Each entry point's `Program.cs` constructs its own implementation and hands it to `ShellBridgeApp`; nothing is chosen at run time.

- `ShellBridge.Linux/LinuxPlatform`: login bash, `setsid` for detached jobs, session-based tree kill via `/proc` (a command that calls `setsid` itself escapes it), libc `kill`/`fallocate`, state created 0700/0600.
- `ShellBridge.Windows/WindowsPlatform` + `PowerShellScript`: PowerShell 7 discovery, script-file delivery (UTF-8, exact `-Command` exit semantics), `CreateProcessW` (suspended, then placed in a named job object whose handle is also left inside the wrapper) for detached jobs, job-object termination for tree kill, sparse-file zeroing for the output cap.

Publish with `scripts/publish-win.ps1` (Windows) and `scripts/publish-linux.sh` (Linux/WSL), each on its own OS because Native AOT links natively. `obj/` and `bin/` are split per OS (`obj/Windows_NT`, `obj/Unix`) so building from Windows and WSL on the same drive does not clash.

## Startup

The server must not read or watch its working directory: Claude Desktop starts the WSL instance in `C:\Windows\System32` and other launchers use arbitrary (possibly huge) trees. The generic .NET host does exactly that (working directory as content root, recursive inotify watches for `appsettings.json` reload), so `ShellBridgeApp` builds the host with `Host.CreateEmptyApplicationBuilder` (no default configuration sources, content root pinned to the application directory). Startup time is therefore independent of the cwd; `StartupTests` guards this (large tree, no inotify descriptor, `tools/list` answered quickly).

Measured on the author's machine (Windows 11, WSL2 Ubuntu-24.04 already running, 7 launches each, from `C:\Windows\System32`, time from process launch to the `tools/list` response, as Claude Desktop launches the server):

| Instance | Launch command | median | max |
|---|---|---|---|
| WSL | `wsl.exe -d Ubuntu-24.04 -e /home/<user>/.local/bin/shellbridge` | 41 ms | 62 ms |
| Windows | `shellbridge.exe` | 38 ms | 111 ms |

(Both under the 1 s requirement of AC 2.) The time with WSL stopped was not re-measured: it is dominated by `wsl.exe` booting the VM, not by ShellBridge. Before this fix the WSL instance started from a home directory with a large tree (`~/.npm/_cacache`) took 8 to 37 s to answer; after it, 19 ms.

## State

Per-OS state directory (see [configuration](configuration.md)). Jobs live on disk, which is what lets them survive server restarts.
