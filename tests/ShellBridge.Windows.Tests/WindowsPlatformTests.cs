using ShellBridge.Config;
using ShellBridge.Platform;
using ShellBridge.Windows;

namespace ShellBridge.Tests;

public class WindowsContractTests : PlatformContractTests
{
    protected override ShellPlatform CreatePlatform(ShellBridgeConfig config) => new WindowsPlatform(config);
    protected override string Cmd(string posix, string pwsh) => pwsh;
}
