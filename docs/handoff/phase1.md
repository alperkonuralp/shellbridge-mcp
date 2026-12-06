# ShellBridge MCP (Phase 1) — Implementation Handoff

## Context

- **What:** A local MCP server, run as two instances, that lets Claude Desktop execute commands on the Windows host and inside WSL, including long-running background jobs. It replaces the third-party CursorTouch **Windows-MCP** (Python, MIT) currently installed in Claude Desktop.
- **Why replace Windows-MCP:**
  - It is not a Microsoft product; it is a third-party Python project with anonymous telemetry (PostHog) enabled by default.
  - Startup is slow (uvx package resolution + Python/COM imports); tools appear in Claude Desktop with a noticeable delay after every restart.
  - Its command tool is Windows-only. Reaching WSL requires `wsl -e bash -lc "..."` wrapped inside PowerShell, which breaks quoting; the model works around this by base64-encoding scripts (`echo <b64> | base64 -d | bash`).
- **Observed usage (Claude Desktop MCP log for Windows-MCP):** `Shell` 9 calls; `State`, `Wait` 2 each; `App`, `Click`, `Scrape`, `Shortcut`, `Type` 1 each. The command tool dominates. Sample is small, but the direction is clear.
- **Primary real-world use:** Claude Desktop drives the RFMS project, which lives in WSL (`Ubuntu-24.04`, `/home/alper/RFMS`, worktrees under `/home/alper/rfms-run`). Typical call chain seen in practice:
  - `wsl -e bash -lc "echo <base64> | base64 -d | bash"` — quoting workaround
  - `wsl -e bash -lc "ls -la /tmp/u.sh; setsid nohup bash /tmp/u.sh >/dev/null 2>&1 &"` — detaching a long job by hand
  - `Start-Sleep -Seconds 75; wsl -e bash -lc "tail -n +11 /tmp/cx23.out | cut -c1-330"` — guessing a wait time, then manually trimming output
- **Same pattern in existing WSL scripts** (`~/cap-bin/run-341.sh`, `status-341.sh`, `cap-overnight.sh`): long jobs started with `timeout`, output redirected to `.out` files and a `progress.log`, status read by grepping the output, waiting done with `sleep 30` / `pgrep` loops. Phase 1 turns these hand-rolled patterns into first-class tools.
- **Key architectural insight:** Claude Desktop can launch a stdio MCP server *inside* WSL by using `wsl.exe` as the command (`wsl.exe -d Ubuntu-24.04 -- /home/alper/.local/bin/shellbridge`); `wsl.exe` passes stdin/stdout through unchanged. So the WSL side does not have to be reached from Windows at all — it can run natively in Linux, where detaching jobs (sessions, process groups) and killing process trees are straightforward.
- **Precedent:** The owner already runs a .NET local stdio MCP (Supertonic TTS) in Claude Desktop — no HTTP service, no Windows service. This project follows the same deployment model.
- **Repository:** https://github.com/alperkonuralp/shellbridge-mcp (public).
- **Current code state:** The repository has just been created and is empty. Everything — code, tests, docs — is built from scratch.
- **Owner's machine (verified):** Windows 11 x64; .NET SDK 10.0.404 and 11.0.100-rc.3 on Windows; PowerShell 7.6 at `C:\Program Files\PowerShell\7\pwsh.exe`; Visual Studio Build Tools 2022 with the MSVC x64 toolset; WSL2 `Ubuntu-24.04` with .NET 10 SDK. The implementing agent runs inside WSL.

## Resolved decisions

- **Three projects, OS split at compile time (decided after the first acceptance round).** `ShellBridge.Core` (shared library: jobs, output capping, audit log, config, MCP tools, models; no OS-specific process code), `ShellBridge.Windows` (win-x64 entry point, Windows platform) and `ShellBridge.Linux` (linux-x64 entry point, Linux platform). Each binary contains only its own platform code; the platform is passed to the shared `ShellBridgeApp` by the entry point instead of being chosen at run time. Tests mirror this: Core tests for shared logic, a platform contract suite run in each platform test project. Tool lists, descriptions, behaviour, state paths, config and CLI flags are unchanged.
- **One shared core, two server instances.** Two binaries are built from the three projects, one per entry point:
  - **`shellbridge.exe`** (`ShellBridge.Windows`) — `win-x64`, runs on Windows, exposes the Windows tools.
  - **`shellbridge`** (`ShellBridge.Linux`) — `linux-x64`, runs inside WSL (launched by Claude Desktop via `wsl.exe`), exposes the WSL tools.
  - The instance's role is fixed at compile time by its entry point — no role flag and no run-time OS check. Shared logic (job store, output capping, audit log, config, MCP plumbing) lives once in `ShellBridge.Core`; only process launching and process-tree handling differ per OS.
- **Tool set per instance:**
  - Windows: `pwsh` + `job_start`, `job_status`, `job_output`, `job_wait`, `job_stop`.
  - WSL: `wsl_bash` + the same five `job_*` tools.
  - Job tools have the same names and shapes on both; Claude Desktop namespaces them by server. Each tool description must state its environment explicitly (e.g. starts with "[Windows]" / "[WSL]").
- **.NET 10 (LTS), pinned.** A `global.json` pins the SDK to the 10.0 feature band so builds never pick up the installed .NET 11 RC.
- **Official MCP C# SDK** (`ModelContextProtocol` NuGet) — no hand-rolled protocol code.
- **Transport: stdio only** — no HTTP, no auth surface.
- **Distribution: Native AOT, one executable per platform** (`win-x64`, `linux-x64`) — no runtime install, no `uvx`/`npx` step at startup. Fast cold start is the main reason this project exists. AOT is mandatory: verify early that the MCP SDK and every dependency are AOT/trim-compatible (zero trim/AOT warnings at publish). If a blocker appears, do NOT silently fall back to a JIT build — stop and report the blocker with options.
- **Repository working copy on the Windows drive:** `C:\Projects\shellbridge-mcp` (agent works at `/mnt/c/Projects/shellbridge-mcp`). The Linux build/tests run with the WSL `dotnet`; the Windows build/tests run with the Windows `dotnet.exe` through WSL interop on the same `C:\` path. Keeping the repo off `\\wsl$` avoids UNC-path problems with the Windows toolchain.
- **Windows shell is PowerShell 7 (`pwsh.exe`)**, not Windows PowerShell 5.1. Resolve it from PATH, falling back to the standard install location.
- **WSL commands run in a bash login shell**, so the environment matches what the user sees in a terminal.
- **Command text is passed through untouched** — no quoting layers. Whatever the model sends (quotes, `$`, backticks, newlines, heredocs, Turkish characters) reaches the shell byte-for-byte. The base64 workaround becomes unnecessary.
- **UTF-8 end to end** for input and output, on both instances.
- **Background jobs survive the MCP call and a server restart.** Claude Desktop restarts servers often; a job started before a restart must still be queryable (status, output) afterwards by the same instance. Job metadata and output are persisted to disk.
- **WSL jobs survive the WSL server process exiting** (Claude Desktop quit → `wsl.exe` exits → server exits; the job keeps running). This replaces today's hand-written `setsid nohup`.
- **Output is always size-capped.** When output exceeds the cap, the tail is kept, a truncation marker is added, and the total size is reported. Default 30,000 characters per response (configurable).
- **Synchronous calls have a timeout.** Default 60 s, max 600 s (per-call parameter). On timeout the whole process tree is killed and partial output is returned with a clear timed-out flag.
- **`job_wait` is bounded.** Default 120 s, max configurable (must stay below Claude Desktop's tool-call timeout). Returns early when the job ends or the awaited pattern appears.
- **`job_status` without an id lists recent jobs** — no separate `job_list` tool; lets the model recover job ids after a restart.
- **Job retention: 7 days**, then job files are removed automatically (configurable).
- **Local audit log** of every tool call (tool, command, start time, duration, exit code; no output), per instance, rotating. This also answers "which tools do I actually use" next time.
- **State locations:** Windows `%LOCALAPPDATA%\ShellBridge\` ; WSL `$XDG_STATE_HOME/shellbridge/` (default `~/.local/state/shellbridge/`). Never the repo or the working directory.
- **Install locations (documented defaults):** Windows — any folder the user picks (README example: `%LOCALAPPDATA%\Programs\ShellBridge\shellbridge.exe`); WSL — `~/.local/bin/shellbridge`.
- **No telemetry, no outbound network calls by the server itself.**
- **Name: `ShellBridge MCP`**, repository `alperkonuralp/shellbridge-mcp`.
- **Documentation lives in the repository and follows GitHub community standards** — the repo is public; a newcomer must be able to understand, install, configure, and contribute without outside context.
- **License: MIT** — confirmed by the owner. Copyright holder: Alper Konuralp.
- **Documentation language: English.**

## Scope: what to build

1. **`pwsh` (Windows instance)** — Runs a PowerShell 7 command and returns stdout, stderr, exit code, duration, and truncation/timeout flags. Optional: working directory, timeout, environment variables.
2. **`wsl_bash` (WSL instance)** — Runs a bash command in a login shell and returns the same result shape as `pwsh`. Optional: working directory, timeout, environment variables.
3. **`job_start` (both)** — Starts a command in the background in that instance's shell and returns immediately with a job id. Optional: working directory, max runtime (job is killed when exceeded), label. Output (stdout + stderr interleaved) is captured to a persistent file.
4. **`job_status` (both)** — With an id: running/exited/killed/timed-out, exit code, start time, elapsed time, output size. Without an id: recent jobs (id, label, state, start time), newest first.
5. **`job_output` (both)** — Returns part of a job's output, size-capped. Modes: last N lines; or "everything since cursor" where the response includes a new cursor so the model reads incrementally without re-reading. Optional regex filter (grep-like).
6. **`job_wait` (both)** — Blocks until the job exits, or until an optional regex appears in new output, or until the wait timeout — whichever comes first. Returns job status plus new output since the last cursor (size-capped).
7. **`job_stop` (both)** — Stops a job and its entire process tree. Reports the final state.
8. **Tool descriptions that steer the model** — Each description states its environment and when to use it: WSL/Linux paths → WSL instance, Windows → Windows instance; `job_*` for anything that may run longer than ~30 s; `job_wait` instead of sleeping; never base64-wrap commands; never call `wsl.exe` from `pwsh` when the WSL instance is available. These descriptions are part of the deliverable and must be reviewed.
9. **Configuration** — One config source per instance (file and/or env vars) for: output cap, timeouts, job retention, state directory, and per-tool enable/disable.
10. **Build & release** — Scripted publish of both AOT executables from the repo, runnable by the owner on Windows (Windows build) and in WSL (Linux build). A GitHub Release attaching both binaries is desirable but not required for Phase 1.
11. **Repository documentation (GitHub community standards)** — all in the repo:
    - `README.md` — what it is and why (incl. the Windows-MCP motivation in one short paragraph), the two-instance model, features, requirements, install for both instances, both Claude Desktop `claude_desktop_config.json` entries (Windows exe; `wsl.exe -d Ubuntu-24.04 -- ~/.local/bin/shellbridge`), how to verify each is running, quick usage examples per tool, configuration summary, link to full docs.
    - `LICENSE` — MIT.
    - `CHANGELOG.md` — Keep a Changelog format, starting with the Phase 1 release.
    - `CONTRIBUTING.md` — how to build and test both targets (incl. Native AOT prerequisites per OS), and how to submit changes.
    - `SECURITY.md` — security model (local stdio, full user-level command execution on Windows and in WSL, no telemetry, audit log, per-tool disable) and how to report a vulnerability.
    - `CODE_OF_CONDUCT.md` — Contributor Covenant.
    - `.github/ISSUE_TEMPLATE/` (bug report, feature request) and `.github/pull_request_template.md`.
    - `docs/` — one page per topic: tool reference (every tool, parameter, default, result shape, example, which instance), configuration reference (every setting, default, env var), background jobs (lifecycle, persistence, restart behavior, retention, WSL idle-shutdown notes), troubleshooting (pwsh missing, distro not found, WSL not running / slow first start, where logs are), architecture overview (two-instance model, shared vs OS-specific parts).
    - Docs must match the actual behavior and defaults of the code at release time.

## Out of scope

- **UI automation** (screenshot, UI tree/snapshot, click, type, shortcut, scroll, app launch/switch) — Phase 2, separate handoff.
- Web scraping, clipboard, registry, process listing, notifications, file-system tools — files are reachable through commands.
- A Windows instance that reaches into WSL (or vice versa) — each instance only runs commands on its own side.
- Supporting distros other than the one the WSL instance runs in; macOS.
- HTTP/SSE transport, remote access, OAuth/bearer auth.
- Command allowlists/sandboxing inside the server — Claude Desktop's per-tool permission prompts are the control.
- Compatibility with Windows-MCP tool names or argument shapes.
- Interactive/TTY programs (prompts waiting for keyboard input). They must fail or time out cleanly, not hang.
- A Windows service, systemd unit, or tray app.
- Removing Windows-MCP from Claude Desktop — the owner does that after acceptance.

## Constraints

- Windows 11 x64 host; WSL2 with `Ubuntu-24.04`.
- Windows instance requires PowerShell 7; if not found, `pwsh` and jobs return a clear error and the server still starts.
- stdio protocol hygiene: nothing but MCP messages on stdout; diagnostics go to stderr/log file. This matters doubly for the WSL instance — nothing in the launch path (e.g. shell profile output) may write to stdout before the server does.
- A misbehaving command must never crash or block the server; one tool call must not block other calls (concurrent jobs and calls are normal).
- Do not log command output to the audit log (it may contain tokens/secrets); commands themselves are logged.
- No run-time dependency on Python, Node, or an installed .NET runtime.
- Native AOT is per-OS: the `win-x64` build must run on Windows (MSVC build tools); the `linux-x64` build runs in WSL (needs clang and zlib dev packages). Document both in `CONTRIBUTING.md`.
- WSL may shut its VM down when idle; verify whether a detached job keeps WSL alive after the WSL instance exits, and document the result (and any `.wslconfig` setting needed) in `docs/`.

## Acceptance criteria

1. **AOT builds:** Both `win-x64` and `linux-x64` executables are Native AOT builds with zero trim/AOT warnings at publish.
2. **Cold start:** Process launch to tool list served is under 1 second for the Windows instance, and for the WSL instance when WSL is already running (measured, reported). WSL instance start time with WSL stopped is measured and reported (no threshold).
3. **No telemetry:** Neither instance makes an outbound network connection (verified during a test session).
4. **Two instances, one codebase:** The same source produces both executables; the Windows instance lists only `pwsh` + `job_*`, the WSL instance only `wsl_bash` + `job_*`.
5. **Quoting:** `wsl_bash` and `pwsh` each return the exact text for a command containing single and double quotes, `$VAR`, backticks, a multi-line here-string/heredoc, and Turkish characters (`ğüşıöçĞÜŞİÖÇ`) — no base64 or escaping by the caller.
6. **Login environment:** `wsl_bash` with `echo $PATH; which dotnet` matches what the user sees in an interactive WSL terminal.
7. **pwsh:** `$PSVersionTable.PSVersion.Major` returns 7; non-zero exit codes and stderr are reported separately from stdout.
8. **Timeout:** A sync `sleep 120` (WSL) / `Start-Sleep 120` (Windows) with timeout 5 s returns in ~5 s with `timedOut: true`, and no leftover process remains.
9. **Output cap:** A command printing 5 MB returns within the cap, shows the tail, a truncation marker, and the total size.
10. **Background job:** `job_start` of a 3-minute loop printing a line every 5 s returns immediately; `job_status` shows running; `job_output` with cursor returns only new lines on each call. Verified on both instances.
11. **job_wait:** Waiting for a pattern that appears after ~20 s returns at ~20 s (not at the wait timeout); waiting on a job that exits returns at exit with the exit code.
12. **Survives restart:** Start a job on each instance, fully quit and relaunch Claude Desktop; `job_status` (no id) still lists the job, it is still running, and its output is still readable.
13. **job_stop:** Stopping a job that spawned child processes stops them too (checked on both instances). On Linux a command that calls `setsid` itself escapes; this is accepted.
14. **Concurrency:** Two jobs and one sync call can run at the same time on one instance without blocking each other.
15. **Retention:** Job files older than the retention period are removed automatically.
16. **Audit log:** Every call is recorded with tool, command, duration, and exit code; no command output is in the log.
17. **Disable a tool:** Disabling a tool via config removes it from that instance's tool list.
18. **Real-world replay:** The three call patterns from the Context section (base64 script, detached job, sleep-then-tail) can each be done with one or two calls of the new tools, without workarounds.
19. **SDK pinned:** Building with only `dotnet` on PATH uses SDK 10.0.x even though 11.0 RC is installed.
20. **Docs complete:** GitHub's Community Standards page for the repo shows all items checked (README, license, code of conduct, contributing, security policy, issue templates, PR template).
21. **Docs accurate:** Following only `README.md`, a fresh machine can install both instances, register them in Claude Desktop, and run one `wsl_bash` and one `pwsh` call successfully. Every tool and setting in the code appears in `docs/` with its real default.
