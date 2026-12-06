# Background jobs

## Lifecycle

`job_start` creates `<state dir>/jobs/<8-hex id>/` and launches the command detached from the server:

- **Linux**: `setsid /bin/sh -c <wrapper>`; the wrapper redirects stdin from `/dev/null`, ignores SIGHUP, runs `bash -lc <command>` (under `timeout -k 5 N` when `maxRuntimeSeconds` is set), then atomically writes the exit code to `exit`.
- **Windows**: a hidden `pwsh` wrapper is started suspended with its own process group and breakaway from the parent job object where permitted (falls back to no breakaway if denied), placed into a named Windows job object (`ShellBridge-Job-<id>`, no kill-on-close, so it outlives the server), then resumed. stdin is NUL, output is appended to `out.log`. The wrapper runs your command in a child `pwsh`, enforces `maxRuntimeSeconds`, and writes `exit` when finished.

The job record (`meta.json`) is saved **before** the process is launched, so a server crash in between cannot leave a running job that cannot be queried. A record that never got a pid is reported as `lost`.

States: `running` → `exited` (exit code available), `killed` (via `job_stop`), `timed-out` (`maxRuntimeSeconds` exceeded; exit code 124 on both platforms), or `lost` (the process disappeared without leaving an exit code, e.g. the machine rebooted, WSL shut down, or the process was killed externally). The job's output so far stays readable, but its real exit status is unknown and the command may or may not have completed; `lost` is an addition for honesty about unknown outcomes. Check the output, and re-run if needed.

## Output and cursors

stdout and stderr are interleaved in `out.log`. A cursor is a byte offset into that file; `job_start` returns `"0"`. `job_output` and `job_wait` return the next cursor. Partial UTF-8 sequences at the end of a read are held back until complete. Each response is capped to the output cap in total (tail kept).

### Per-job log size cap

`out.log` of a single job is capped by `maxJobOutputBytes` (default 50 MiB, env `SHELLBRIDGE_MAX_JOB_OUTPUT_BYTES`), so a runaway job cannot fill the disk during the retention period. When the log grows past the cap, the oldest output is dropped and roughly the last half of the cap is kept. The head is released on disk (Linux: hole punching, Windows: sparse-file zeroing) rather than rewritten, so the file's length and every cursor stay valid; reads that start in the dropped part skip ahead and report `truncated`. The check runs about once a second **while the server is running**; with no server running (Claude Desktop closed) a job can write past the cap until the server starts again.

## Persistence and restarts

Jobs are independent of the server process. After Claude Desktop restarts, `job_status` (no id) lists them from disk, running jobs are still running, and output remains readable. Liveness is re-checked using pid + start time (and boot id on Linux), so a recycled pid is never mistaken for the job.

## Max runtime

`maxRuntimeSeconds` is enforced by the job itself, so it holds even while no server is running (for example Claude Desktop is closed). On Linux `timeout` does it; on **Windows** the `pwsh` wrapper waits for the command with that limit and, when it expires, records the state `timed-out` plus exit code 124 first, then terminates the job's Windows job object. A timed-out job therefore always reports exit code 124. The server does not race the wrapper: only if a job is still running 10 s after its deadline (the wrapper itself died) does the server kill it, writing exit code 124 as well. **At server start** this same check runs for all jobs, so an overdue job is dealt with immediately after Claude Desktop is reopened.

## Stopping

`job_stop` kills the job's whole process group:

- **Windows**: the wrapper and everything it started live in a Windows job object, which is terminated as a whole. This includes grandchildren whose parent already exited. Processes that deliberately leave the job (for example via the shell's broker, as `Start-Process` can) are not reachable.
- **Linux**: every process in the job's session gets SIGTERM, then SIGKILL after a grace period. A command that calls `setsid` itself leaves the session and **escapes** the kill; this is accepted and not handled.

Synchronous commands that time out are killed the same way.

## Retention

At startup and then hourly, finished jobs older than `retentionDays` (default 7) are deleted. Running jobs are never deleted.

## WSL idle shutdown

**Unverified, accepted limitation.** WSL2 may shut its VM down when idle, which would kill jobs running inside it (they then show as `lost`). Whether a detached job keeps the VM alive after the WSL server exits depends on your WSL version and settings. This was **not verified** and ShellBridge does nothing to prevent it. If your jobs must survive Claude Desktop being closed, set `vmIdleTimeout` in `%UserProfile%\.wslconfig`:

```ini
[wsl2]
vmIdleTimeout=-1      ; never shut the VM down when idle
```

(`[general] instanceIdleTimeout=-1` on newer WSL builds.) The author's machine uses `-1`. To test your setup: start a job such as `sleep 600`, quit Claude Desktop, wait longer than the idle timeout, then run `wsl.exe -d Ubuntu-24.04 -e pgrep -a sleep`. If the process is gone, set `vmIdleTimeout=-1` and run `wsl --shutdown` once.

## Known limitations

- Interactive programs are unsupported (stdin is closed).
- On Windows, the job process may inherit some of the launching process's handles; this is harmless but means a job can briefly hold an inherited pipe handle.
