# Architecture

One C# codebase (.NET 10, Native AOT, official `ModelContextProtocol` SDK) is published twice:

```
Claude Desktop
  ├─ stdio ─> shellbridge.exe (win-x64)            tools: pwsh, job_*
  └─ stdio ─> wsl.exe -d Ubuntu-24.04 -e /home/<user>/.local/bin/shellbridge (linux-x64)
                                                    tools: wsl_bash, job_*
```

`wsl.exe` passes stdin/stdout through unchanged, so the WSL instance runs natively in Linux and never reaches across the boundary (and vice versa).

## Shared code (`src/ShellBridge`)

| Area | Responsibility |
|---|---|
| `Program.cs` | Flags, wiring, stdio MCP host. Logging is off unless `SHELLBRIDGE_LOG_LEVEL` is set, and goes to stderr. |
| `Tools/ToolFactory.cs` | Builds the MCP tools and their model-steering descriptions; audits every call; honors disabled tools. |
| `Core/` | `CommandRunner` (sync execution, timeout, output pumps), `TailBuffer`/`TextCap` (tail-keeping caps), JSON source-generation context (AOT-safe). |
| `Jobs/` | `JobStore` (on-disk layout), `JobManager` (start/status/output/wait/stop, cursors, regex, retention), `JobJanitor` (periodic cleanup and deadline enforcement). |
| `Config/` | Env > `config.json` > defaults. |
| `Audit/` | JSONL audit log with rotation. |

## OS-specific code (`Platform/`)

`ShellPlatform` is the abstraction; `Create` picks the implementation at run time.

- `LinuxPlatform`: login bash, `setsid` for detached jobs, session-based tree kill via `/proc`, libc `kill`.
- `WindowsPlatform` + `PowerShellScript`: PowerShell 7 discovery, script-file delivery (UTF-8, exact `-Command` exit semantics), `CreateProcessW` for detached jobs, `Process.Kill(true)` for tree kill.

The same source produces both builds: `dotnet publish -r win-x64` and `-r linux-x64`, each on its own OS because Native AOT links natively.

## State

Per-OS state directory (see [configuration](configuration.md)). Jobs live on disk, which is what lets them survive server restarts.
