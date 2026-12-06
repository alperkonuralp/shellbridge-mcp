# Security Policy

## Security model

ShellBridge is a **local stdio** MCP server. It is started by Claude Desktop, talks only over stdin/stdout, and opens no network listeners or outbound connections. It sends **no telemetry**.

It deliberately executes arbitrary commands with the **full privileges of your user**, on Windows (`pwsh`) and inside WSL (`wsl_bash`). There is no allowlist or sandbox in the server; the control is Claude Desktop's per-tool permission prompts. Treat anything that can talk to the server as able to run code as you.

Mitigations available to you:

- **Disable tools** you do not want exposed (`SHELLBRIDGE_DISABLED_TOOLS` or `disabledTools` in `config.json`), e.g. `job_start,job_stop`.
- **Audit log**: every call is recorded as JSONL at `<state dir>/logs/audit.jsonl` with tool, command, duration, and exit code. Command output is never logged. Commands themselves are logged, so do not put secrets in command lines. The log is rotated. On Linux the state, logs and jobs directories are created 0700 and every file in them (audit log, job metadata and output) 0600 from the start, never created loose and tightened later; older directories are tightened at startup. On Windows the state lives under `%LOCALAPPDATA%`, protected by the user profile ACLs. Job output can contain secrets and is kept for `retentionDays`.
- Job directories contain captured output (which may include secrets). They live in the per-user state directory and are removed after the retention period (default 7 days).

## Reporting a vulnerability

Please report privately via GitHub's [private vulnerability reporting](https://github.com/alperkonuralp/shellbridge-mcp/security/advisories/new) for this repository. Do not open a public issue. Expect an acknowledgement within a few days.

## Supported versions

Only the latest release is supported.
