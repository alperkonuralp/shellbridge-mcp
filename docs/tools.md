# Tool reference

Tool results are JSON (camelCase, null fields omitted). Errors are returned as MCP tool errors with a clear message. Output caps and timeouts below are the defaults; see [configuration](configuration.md).

| Tool | Windows instance | WSL instance |
|---|---|---|
| `pwsh` | yes | no |
| `wsl_bash` | no | yes |
| `job_start`, `job_status`, `job_output`, `job_wait`, `job_stop` | yes | yes |

Each instance runs commands only on its own side. Descriptions shown to the model begin with `[Windows]` or `[WSL]` and tell it which instance to pick, to use `job_*` for anything over ~30 s, to use `job_wait` instead of sleeping, and never to base64-wrap commands.

## `pwsh` / `wsl_bash`

Runs a command and waits. `pwsh` uses PowerShell 7 (`-NoProfile -NonInteractive`, UTF-8 I/O); `wsl_bash` uses a **login** bash (`bash -l -c`), so PATH matches an interactive WSL terminal. The command text is passed untouched. stdin is closed, so programs that wait for input fail or time out instead of hanging.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `command` | string, required | | Command or script text, multi-line allowed. |
| `workingDirectory` | string | server's cwd | Native path format of the instance. Missing directory is an error. |
| `timeoutSeconds` | int | 60 | Clamped to 1..600. On expiry the whole process tree is killed. |
| `environment` | object | | Extra environment variables (name → value). |

Result:

```json
{"stdout": "...", "stderr": "...", "exitCode": 0, "timedOut": false, "durationMs": 12,
 "stdoutTruncated": false, "stderrTruncated": false, "stdoutTotalChars": 3, "stderrTotalChars": 0}
```

- The cap (default 30000 characters) applies to the **whole response**: `stdout` and `stderr` share it. A stream that fits in half the cap is returned in full and the other gets the rest; otherwise each gets half. The tail of each is kept, preceded by a marker line (`[ShellBridge: output truncated, showing the last N of M characters]`, not counted in the cap), and `*TotalChars` gives the full size.
- Text is returned as UTF-8 as-is (no `\uXXXX` escaping of non-ASCII characters or apostrophes).
- On timeout `timedOut` is true and `exitCode` is absent. `error` is set for launch failures (for example PowerShell 7 not found).
- `pwsh` exit code semantics match `pwsh -Command`: the native exit code if one ran last, `1` if the last statement failed, or an explicit `exit N`.

Example: `{"command": "echo \"it's $HOME\"", "timeoutSeconds": 10}`.

## `job_start`

Starts a background job in the instance's shell, detached from the server (it survives server restarts). Returns immediately. stdout and stderr are interleaved into one persistent file.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `command` | string, required | | |
| `workingDirectory` | string | | |
| `maxRuntimeSeconds` | int | unlimited | Job is killed when exceeded; state `timed-out`. |
| `label` | string | | Shown in `job_status` listings. |
| `environment` | object | | |

Result: `{"jobId": "a1b2c3d4", "state": "running", "target": "wsl", "startedAtUtc": "...", "cursor": "0", "label": "..."}`. Use `cursor: "0"` to read from the start.

## `job_status`

Without `id`: the 20 most recent jobs, newest first: `{"jobs": [{"id", "label", "target", "state", "startedAtUtc"}]}`. With `id`: `{"id", "label", "target", "state", "exitCode", "startedAtUtc", "elapsedSeconds", "outputBytes", "command", "workingDirectory", "maxRuntimeSeconds"}`.

States: `running`, `exited`, `killed`, `timed-out`, `lost` (see [jobs](jobs.md)).

## `job_output`

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `id` | string, required | | |
| `lines` | int | 50 (max 5000) | Last N lines. Ignored when `cursor` is given. |
| `cursor` | string | | Everything written since this cursor. |
| `filter` | string | | Regular expression; only matching lines (like grep). Invalid or catastrophic patterns return an error. |

Result: `{"id", "state", "exitCode", "output", "cursor", "truncated", "outputBytes"}`. Pass the returned `cursor` to the next call to read incrementally. The output is capped (30000 characters, tail kept); `truncated` indicates data was skipped.

## `job_wait`

Blocks until the job exits, `pattern` matches new output, or the wait times out.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `id` | string, required | | |
| `pattern` | string | | Regular expression searched in new output. |
| `timeoutSeconds` | int | 120 (max 300) | |
| `cursor` | string | now (end of current output) | Only output after the cursor is searched and returned. |

Result: `{"id", "state", "exitCode", "matched", "waitTimedOut", "waitedSeconds", "output", "cursor", "truncated", "outputBytes"}`. Calls do not block other calls.

## `job_stop`

Stops the job and its entire process tree. Result: `{"id", "state", "exitCode"}` (`killed`, or the final state if it had already ended).
