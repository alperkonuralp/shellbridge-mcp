# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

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

### Changed
- Documented WSL launch is `wsl.exe -d <distro> -e /home/<user>/.local/bin/shellbridge` (no shell, no `~`).
