# Background jobs

## Lifecycle

`job_start` creates `<state dir>/jobs/<8-hex id>/` and launches the command detached from the server:

- **Linux**: `setsid /bin/sh -c <wrapper>`; the wrapper redirects stdin from `/dev/null`, ignores SIGHUP, runs `bash -lc <command>` (under `timeout -k 5 N` when `maxRuntimeSeconds` is set), then atomically writes the exit code to `exit`.
- **Windows**: a hidden `pwsh` wrapper is started with its own process group and breakaway from the parent job object where permitted (falls back to no breakaway if denied), stdin from NUL, output appended to `out.log`. The wrapper runs your command in a child `pwsh`, enforces `maxRuntimeSeconds`, and writes `exit` when finished.

States: `running` → `exited` (exit code available), `killed` (via `job_stop`), `timed-out` (`maxRuntimeSeconds` exceeded; exit code 124 on both platforms), or `lost` (the process disappeared without leaving an exit code, e.g. the machine rebooted, WSL shut down, or the process was killed externally). The job's output so far stays readable, but its real exit status is unknown and the command may or may not have completed; `lost` is an addition for honesty about unknown outcomes. Check the output, and re-run if needed.

## Output and cursors

stdout and stderr are interleaved in `out.log`. A cursor is a byte offset into that file; `job_start` returns `"0"`. `job_output` and `job_wait` return the next cursor. Partial UTF-8 sequences at the end of a read are held back until complete. Each response is capped to the output cap in total (tail kept).

## Persistence and restarts

Jobs are independent of the server process. After Claude Desktop restarts, `job_status` (no id) lists them from disk, running jobs are still running, and output remains readable. Liveness is re-checked using pid + start time (and boot id on Linux), so a recycled pid is never mistaken for the job.

## Max runtime

`maxRuntimeSeconds` is enforced by the job itself, so it holds even while no server is running (for example Claude Desktop is closed). On Linux `timeout` does it; on **Windows** the `pwsh` wrapper waits for the command with that limit, kills its whole process tree when it expires, records the state `timed-out` and exits with code 124. As a backstop (for instance if the wrapper itself was killed), a running server also checks every 5 s and on every status/list/wait call, and **at startup immediately kills any overdue Windows job**.

## Stopping

`job_stop` kills the whole process tree (Linux: every process in the job's session, TERM then KILL after a grace period; Windows: tree kill). No orphans remain.

## Retention

At startup and then hourly, finished jobs older than `retentionDays` (default 7) are deleted. Running jobs are never deleted.

## WSL idle shutdown

WSL2 may shut its VM down when idle, which would kill jobs running inside it (they would then show as `lost`). Whether a detached job keeps the VM alive after the WSL server exits depends on your WSL version and settings; this was **not independently verified** across configurations. In `%UserProfile%\.wslconfig`:

```ini
[wsl2]
vmIdleTimeout=-1      ; never shut the VM down when idle
```

(`[general] instanceIdleTimeout=-1` on newer WSL builds.) The author's machine uses `-1`. To test your setup: start a job such as `sleep 600`, quit Claude Desktop, wait longer than the idle timeout, then run `wsl.exe -d Ubuntu-24.04 -e pgrep -a sleep`. If the process is gone, set `vmIdleTimeout=-1` and run `wsl --shutdown` once.

## Known limitations

- Interactive programs are unsupported (stdin is closed).
- On Windows, the job process may inherit some of the launching process's handles; this is harmless but means a job can briefly hold an inherited pipe handle.
