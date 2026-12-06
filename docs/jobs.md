# Background jobs

## Lifecycle

`job_start` creates `<state dir>/jobs/<8-hex id>/` and launches the command detached from the server:

- **Linux**: `setsid /bin/sh -c <wrapper>`; the wrapper redirects stdin from `/dev/null`, ignores SIGHUP, runs `bash -lc <command>` (under `timeout -k 5 N` when `maxRuntimeSeconds` is set), then atomically writes the exit code to `exit`.
- **Windows**: a hidden `pwsh` is started with its own process group and breakaway from the parent job object where permitted (falls back to no breakaway if denied), stdin from NUL, output appended to `out.log`; a wrapper script writes `exit` when finished.

States: `running` → `exited` (exit code available), `killed` (via `job_stop`), `timed-out` (`maxRuntimeSeconds` exceeded; exit code 124 on Linux), or `lost` (the process disappeared without leaving an exit code, e.g. the machine rebooted or WSL shut down). `lost` is an addition for honesty about unknown outcomes.

## Output and cursors

stdout and stderr are interleaved in `out.log`. A cursor is a byte offset into that file; `job_start` returns `"0"`. `job_output` and `job_wait` return the next cursor. Partial UTF-8 sequences at the end of a read are held back until complete. Responses are capped to the output cap (tail kept).

## Persistence and restarts

Jobs are independent of the server process. After Claude Desktop restarts, `job_status` (no id) lists them from disk, running jobs are still running, and output remains readable. Liveness is re-checked using pid + start time (and boot id on Linux), so a recycled pid is never mistaken for the job.

## Max runtime

On Linux `timeout` enforces `maxRuntimeSeconds` even when no server is running. On **Windows** it is enforced by the server (checked every 5 s and on every status/list/wait call); if the server is not running when the deadline passes, the job is stopped the next time a server instance looks at it.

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

(`[general] instanceIdleTimeout=-1` on newer WSL builds.) The author's machine uses `-1`. To test your setup: start a job such as `sleep 600`, quit Claude Desktop, wait longer than the idle timeout, then run `wsl.exe -d Ubuntu-24.04 -- pgrep -a sleep`. If the process is gone, set `vmIdleTimeout=-1` and run `wsl --shutdown` once.

## Known limitations

- Interactive programs are unsupported (stdin is closed).
- On Windows, the job process may inherit some of the launching process's handles; this is harmless but means a job can briefly hold an inherited pipe handle.
