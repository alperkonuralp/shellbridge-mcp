# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0] - 2026-12-07

### Added
- Two-instance MCP server from one codebase: Windows (`pwsh`) and WSL (`wsl_bash`), both Native AOT.
- Background job tools `job_start`, `job_status`, `job_output`, `job_wait`, `job_stop` with persistent output, cursors, regex filter/wait, tree kill, retention, and restart survival.
- Configuration via environment variables and `config.json`; per-tool disable.
- JSONL audit log (commands only, never output).
- Publish scripts for both targets, xunit tests, and project documentation.

### Fixed
- `publish-win.ps1` no longer fails with a long `PATH` ("The input line is too long", MSB3073).
- JSON responses contain non-ASCII characters and apostrophes as-is instead of `\uXXXX` escapes.
- Windows `maxRuntimeSeconds` is enforced by the job wrapper, so it holds while the server is down; overdue jobs are also killed at server start.
- The output cap is now a total per response (stdout + stderr), not per stream.
- Startup no longer depends on the working directory: the host no longer watches the cwd for config files (it used to set up recursive inotify watches there, stalling for seconds in large trees such as `/mnt/c/WINDOWS/system32`).
- A timed-out Windows job always reports exit code 124; the server only steps in as a late backstop instead of racing the wrapper.
- Windows jobs and synchronous commands run in a job object, so grandchildren whose parent already exited are killed too.
- Job metadata is saved before the process is launched.
- Linux state directories are 0700 and files 0600 from creation; stale Windows temp scripts are cleaned up.
- `shell` and `job_start` tools are annotated as open-world.

- New `maxJobOutputBytes` setting: per-job output log cap that keeps the tail.

### Changed
- Documented WSL launch is `wsl.exe -d <distro> -e /home/<user>/.local/bin/shellbridge` (no shell, no `~`).

[Unreleased]: https://github.com/alperkonuralp/shellbridge-mcp/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/alperkonuralp/shellbridge-mcp/releases/tag/v1.0.0
