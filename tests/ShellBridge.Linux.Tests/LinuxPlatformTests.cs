using ShellBridge.Config;
using ShellBridge.Linux;
using ShellBridge.Platform;

namespace ShellBridge.Tests;

public class LinuxContractTests : PlatformContractTests
{
    protected override ShellPlatform CreatePlatform(ShellBridgeConfig config) => new LinuxPlatform();
    protected override string Cmd(string posix, string pwsh) => posix;
}
