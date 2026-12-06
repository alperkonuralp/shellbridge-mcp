# Configuration reference

Each instance has one configuration source: environment variables and/or a `config.json`. Precedence: **environment variable > config file > default**. Invalid or non-positive values are ignored. A broken config file produces a warning on stderr and defaults are used.

The config file is `<state dir>/config.json`, or the path in `SHELLBRIDGE_CONFIG`. With Claude Desktop, set env vars in the server's `"env"` block (for the WSL instance, put them in `config.json` instead, or export them in the login profile: `wsl.exe` does not forward arbitrary variables).

| Setting (`config.json` key) | Environment variable | Default |
|---|---|---|
| `stateDir` | `SHELLBRIDGE_STATE_DIR` | Windows: `%LOCALAPPDATA%\ShellBridge`; Linux: `$XDG_STATE_HOME/shellbridge`, else `~/.local/state/shellbridge` |
| `outputCap` (characters per response, shared by stdout and stderr) | `SHELLBRIDGE_OUTPUT_CAP` | 30000 |
| `defaultTimeoutSeconds` | `SHELLBRIDGE_DEFAULT_TIMEOUT_SECONDS` | 60 |
| `maxTimeoutSeconds` | `SHELLBRIDGE_MAX_TIMEOUT_SECONDS` | 600 |
| `waitDefaultSeconds` | `SHELLBRIDGE_WAIT_DEFAULT_SECONDS` | 120 |
| `waitMaxSeconds` | `SHELLBRIDGE_WAIT_MAX_SECONDS` | 300 |
| `retentionDays` | `SHELLBRIDGE_RETENTION_DAYS` | 7 |
| `maxJobOutputBytes` (per job log; the oldest output is dropped beyond it) | `SHELLBRIDGE_MAX_JOB_OUTPUT_BYTES` | 52428800 |
| `auditMaxBytes` (per file) | `SHELLBRIDGE_AUDIT_MAX_BYTES` | 5242880 |
| `pwshPath` (Windows) | `SHELLBRIDGE_PWSH_PATH` | PATH lookup, then `%ProgramFiles%\PowerShell\7\pwsh.exe` |
| `disabledTools` (array) | `SHELLBRIDGE_DISABLED_TOOLS` (comma/space/semicolon separated) | none |
| | `SHELLBRIDGE_CONFIG` | `<state dir>/config.json` |
| | `SHELLBRIDGE_LOG_LEVEL` | unset: no logging. Set (`Debug`, `Information`, ...) to log to **stderr**. |

Default timeouts are clamped to the maximums.

Example `config.json`:

```json
{ "outputCap": 20000, "retentionDays": 3, "disabledTools": ["job_stop"] }
```

## State directory layout

```
<state dir>/
  config.json        optional
  logs/audit.jsonl   (+ .1 .. .3 rotated)
  jobs/<id>/         meta.json, out.log, exit, ...
  tmp/               temporary scripts (Windows)
```

## Audit log

One JSON object per call: `ts`, `tool`, `target`, `command`, `jobId` (when applicable), `durationMs`, `exitCode`, `status` (`ok`, `error`, `timed-out`, `started`, ...). Output is never recorded. The file rotates at `auditMaxBytes`, keeping three old files; on Linux it is created with mode 0600.
