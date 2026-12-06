using ShellBridge.Config;
using ShellBridge.Linux;
using ShellBridge.Platform;

namespace ShellBridge.Tests;

public class LinuxContractTests : PlatformContractTests
{
    protected override ShellPlatform CreatePlatform(ShellBridgeConfig config) => new LinuxPlatform();
    protected override string Cmd(string posix, string pwsh) => posix;
}

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public class LinuxPermissionTests
{
    [Fact]
    public async Task StateIsPrivateFromCreation()
    {
        using var t = new TempState();
        var cfg = t.Config();
        SecureFs.EnsureStateDirs(cfg);
        var jm = new Jobs.JobManager(cfg, new LinuxPlatform(), new Jobs.JobStore(cfg));
        var start = jm.Start("echo secret", null, null, null, null);
        await jm.WaitAsync(start.JobId, null, 30, null, default);
        new Audit.AuditLog(cfg).Write(new Audit.AuditEntry { Tool = "t" });

        var all = Directory.EnumerateFileSystemEntries(t.Dir, "*", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(all);
        foreach (var e in all)
        {
            var mode = File.GetUnixFileMode(e);
            var expected = Directory.Exists(e) ? SecureFs.PrivateDir : SecureFs.PrivateFile;
            Assert.True(mode == expected, $"{e} is {mode}, expected {expected}");
        }
    }
}
