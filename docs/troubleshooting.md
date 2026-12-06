# Troubleshooting

**Where are logs?** Claude Desktop MCP logs: `%APPDATA%\Claude\logs\mcp-server-<name>.log` (server stderr). Audit log: `<state dir>/logs/audit.jsonl`. For debug output set `SHELLBRIDGE_LOG_LEVEL=Debug` (goes to stderr only).

**Check the binary.** `shellbridge --version` and `shellbridge --list-tools` run without starting the server.

**`pwsh` or jobs say PowerShell 7 was not found (Windows).** Install PowerShell 7 (`winget install Microsoft.PowerShell`) or set `SHELLBRIDGE_PWSH_PATH`/`pwshPath`. The server still starts and the tools return this error.

**Distro not found / WSL instance does not start.** Check `wsl.exe -l -v` for the exact distro name and use it after `-d` in `claude_desktop_config.json`. Confirm the binary exists: `wsl.exe -d Ubuntu-24.04 -e ls -l /home/<user>/.local/bin/shellbridge` and is executable (`chmod +x`).

**First start of WSL is slow.** If WSL is stopped, `wsl.exe` boots the VM first (seconds); later launches take a fraction of a second. Disabling `vmIdleTimeout` keeps it running (see [jobs](jobs.md)).

**Server shows "failed"/invalid JSON in Claude Desktop (WSL).** Something wrote to stdout before the server. ShellBridge itself writes only MCP messages; check that `wsl.exe -d Ubuntu-24.04 -e /home/<user>/.local/bin/shellbridge --version` prints only the version line. Launch the binary with `-e` (no shell) so profile scripts cannot write to stdout.

**`~` is not expanded in the config.** Use the absolute path with `-e`: `"args": ["-d", "Ubuntu-24.04", "-e", "/home/<user>/.local/bin/shellbridge"]`. `-e` runs the binary without a shell, so `~` is never expanded.

**Jobs show `lost`.** The job process vanished with no exit code (reboot, WSL shutdown, external kill), so its real outcome is unknown; its output so far is still readable. See [jobs](jobs.md).

**A Windows job ran past `maxRuntimeSeconds`.** The limit is enforced by the job's own wrapper, so it holds while Claude Desktop is closed; any overdue job that somehow survived is killed when the server next starts. See [jobs](jobs.md).

**Commands with a trailing background process return slowly.** Sync calls wait for the output pipes to close, but give up 1.5 s after the shell exits so a background grandchild cannot hang a call. For genuinely long work, use `job_start`.

**Output cut off.** Only the last `outputCap` characters in total (stdout and stderr share the cap) are returned; raise `SHELLBRIDGE_OUTPUT_CAP` or use `job_output` with `filter`.

**Build fails with NU1903 on Linux.** Use .NET SDK 10.0.404 or newer; see [CONTRIBUTING](../CONTRIBUTING.md).

**`publish-win.ps1` fails with "The input line is too long", then `'link' is not recognized` (MSB3073).** A very long `PATH` (several thousand characters) overflows cmd's 8,191-character limit when the ILCompiler's MSVC environment setup extends it. `scripts/publish-win.ps1` now handles this itself: for the publish it removes duplicate and non-existent `PATH` entries and, if `PATH` is still long, uses a minimal one (dotnet and the Windows system folders), then restores your `PATH`. If you run `dotnet publish -r win-x64` directly, do the same: shorten `PATH` for that shell or run it from a clean one.
