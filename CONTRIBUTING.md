# Contributing

Thanks for helping! Please follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Prerequisites

The SDK is pinned by `global.json` (10.0.x, `latestFeature` roll-forward). Use **SDK 10.0.404 or newer on every OS, including inside WSL** (10.0.400 and older 10.0.x SDKs bundle an ILCompiler with a known advisory, which fails restore with NU1903). Check with `dotnet --version`.

Native AOT is per-OS: build each target on its own OS.

- **Windows (`win-x64`)**: .NET SDK 10 and *Visual Studio Build Tools 2022* with the "Desktop development with C++" workload (MSVC x64). PowerShell 7 is needed at run time and by `scripts/publish-win.ps1`, which copes with very long `PATH` values (see [troubleshooting](docs/troubleshooting.md)).
- **Linux/WSL (`linux-x64`)**: .NET SDK 10, `clang` and `zlib1g-dev` (`sudo apt install clang zlib1g-dev`).

## Build and test

```bash
# WSL / Linux
dotnet test tests/ShellBridge.Tests
./scripts/publish-linux.sh            # artifacts/linux-x64/shellbridge
```

```powershell
# Windows (PowerShell 7)
dotnet test tests/ShellBridge.Tests
./scripts/publish-win.ps1             # artifacts/win-x64/shellbridge.exe
```

Publishing must produce **zero warnings** (warnings are errors; the code is trim/AOT clean). Avoid reflection-based serialization; add new JSON types to `ShellBridgeJson` in `Core/Models.cs`. The tests run on both OSes and use the native shell of each.

Never write anything but MCP messages to stdout: diagnostics go to stderr (set `SHELLBRIDGE_LOG_LEVEL`).

## Submitting changes

1. Open an issue for larger changes first.
2. Branch, make focused commits, add or update tests and docs (`docs/` must match real behavior and defaults).
3. Run the tests on the OS(es) you touched; for platform-specific code, test both.
4. Open a pull request using the template.
