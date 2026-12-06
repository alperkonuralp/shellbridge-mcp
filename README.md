# ShellBridge MCP

A small, fast, local [MCP](https://modelcontextprotocol.io) server that lets Claude Desktop run commands on **Windows (PowerShell 7)** and **inside WSL (bash)**, including long-running background jobs that survive a Claude Desktop restart.

It exists because the third-party Windows-MCP server it replaces is slow to start, sends anonymous telemetry, and can only reach WSL through quoting-fragile `wsl -e bash -lc "..."` wrappers (which pushes models into base64 workarounds). ShellBridge is a single Native AOT executable per OS, starts in milliseconds, makes no network connections, and runs bash natively inside WSL.

## Two instances, one codebase

| Instance | Build | Tools | Launched by Claude Desktop as |
|---|---|---|---|
| Windows | `win-x64` Native AOT | `pwsh`, `job_*` | `shellbridge.exe` |
| WSL | `linux-x64` Native AOT | `wsl_bash`, `job_*` | `wsl.exe -d Ubuntu-24.04 -e /home/<user>/.local/bin/shellbridge` |

Each instance only runs commands on its own side and keeps its own job state. See [docs/architecture.md](docs/architecture.md).

## Features

- `pwsh` / `wsl_bash`: run a command; stdout, stderr, exit code, duration, timeout and truncation flags. Commands are passed through untouched (no base64, no escaping).
- `job_start`, `job_status`, `job_output`, `job_wait`, `job_stop`: background jobs with persistent output, cursor-based incremental reads, regex filtering/waiting, and whole-process-tree stop.
- Output cap, timeouts, retention, state directory, per-tool disable: configurable.
- JSONL audit log (commands, never output). No telemetry.

## Requirements

- Windows 11 x64, WSL2 with `Ubuntu-24.04`, PowerShell 7 (`pwsh.exe`) for the Windows instance.
- To build: .NET SDK 10.0.x (pinned by `global.json`) plus Native AOT prerequisites; see [CONTRIBUTING.md](CONTRIBUTING.md). No .NET runtime is needed to run the binaries.

## Install

**Windows instance** (in PowerShell 7, from the repo):

```powershell
./scripts/publish-win.ps1 -Output C:\Tools\ShellBridge   # -> C:\Tools\ShellBridge\shellbridge.exe
```

**WSL instance** (in WSL, from the repo):

```bash
./scripts/install-wsl.sh    # -> ~/.local/bin/shellbridge
```

## Claude Desktop configuration

Add both entries to `claude_desktop_config.json` (`%APPDATA%\Claude\`):

```json
{
  "mcpServers": {
    "shellbridge-windows": {
      "command": "C:\\Tools\\ShellBridge\\shellbridge.exe"
    },
    "shellbridge-wsl": {
      "command": "wsl.exe",
      "args": ["-d", "Ubuntu-24.04", "-e", "/home/<user>/.local/bin/shellbridge"]
    }
  }
}
```

Replace `<user>` with your WSL user name. `-e` runs the binary directly, without a shell, so there is no `~` expansion to worry about and no profile output can pollute stdout. Fully quit and relaunch Claude Desktop.

## Verify

- Run `shellbridge --version` and `shellbridge --list-tools` (each instance prints its own tools; nothing is started).
- In Claude Desktop, both servers should show their tools. Ask Claude to run `$PSVersionTable.PSVersion` via `pwsh` and `echo $PATH` via `wsl_bash`.
- Claude Desktop's MCP logs (`%APPDATA%\Claude\logs\mcp-server-*.log`) show startup problems; see [docs/troubleshooting.md](docs/troubleshooting.md).

## Usage examples

| Tool | Example |
|---|---|
| `pwsh` | `{"command": "Get-ChildItem C:\\Projects | Select -First 5", "timeoutSeconds": 30}` |
| `wsl_bash` | `{"command": "cd ~/proj && git status --short", "timeoutSeconds": 30}` |
| `job_start` | `{"command": "dotnet test", "workingDirectory": "/home/me/proj", "label": "tests", "maxRuntimeSeconds": 1800}` → `{"jobId": "a1b2c3d4", "cursor": "0", ...}` |
| `job_status` | `{}` lists recent jobs; `{"id": "a1b2c3d4"}` shows one |
| `job_output` | `{"id": "a1b2c3d4", "cursor": "0"}` → new output plus the next cursor; `{"id": "...", "lines": 20, "filter": "error"}` |
| `job_wait` | `{"id": "a1b2c3d4", "pattern": "Passed!|Failed!", "timeoutSeconds": 300, "cursor": "..."}` |
| `job_stop` | `{"id": "a1b2c3d4"}` |

## Configuration

Environment variables or a `config.json` in the state directory; env wins. Key settings: `SHELLBRIDGE_STATE_DIR`, `SHELLBRIDGE_OUTPUT_CAP` (30000), `SHELLBRIDGE_DEFAULT_TIMEOUT_SECONDS` (60), `SHELLBRIDGE_RETENTION_DAYS` (7), `SHELLBRIDGE_DISABLED_TOOLS`. Full list: [docs/configuration.md](docs/configuration.md).

## Documentation

[Tool reference](docs/tools.md) · [Configuration](docs/configuration.md) · [Background jobs](docs/jobs.md) · [Troubleshooting](docs/troubleshooting.md) · [Architecture](docs/architecture.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [Changelog](CHANGELOG.md)

## License

[MIT](LICENSE) © Alper Konuralp
