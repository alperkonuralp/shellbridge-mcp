using ShellBridge.Config;
using ShellBridge.Platform;
using ShellBridge.Windows;

namespace ShellBridge.Tests;

public class WindowsContractTests : PlatformContractTests
{
    protected override ShellPlatform CreatePlatform(ShellBridgeConfig config) => new WindowsPlatform(config);
    protected override string Cmd(string posix, string pwsh) => pwsh;
}

public class WindowsProcessTreeTests
{
    // The grandchild's parent exits right away, so there is no parent link left for Process.Kill(true) to follow.
    private static string SpawnOrphan(string dir, string pidFile)
    {
        Directory.CreateDirectory(dir);
        var inner = Path.Combine(dir, "inner.ps1");
        File.WriteAllText(inner,
            $"$p = [Diagnostics.Process]::Start('pwsh', '-NoProfile -Command Start-Sleep 300'); [IO.File]::WriteAllText('{pidFile}', [string]$p.Id)");
        return $"$m = [Diagnostics.Process]::Start('pwsh', '-NoProfile -File \"{inner}\"'); $m.WaitForExit(); Start-Sleep 300";
    }

    private static async Task<int> WaitForPid(string file)
    {
        for (var i = 0; i < 100; i++)
        {
            if (File.Exists(file) && int.TryParse(File.ReadAllText(file), out var pid)) return pid;
            await Task.Delay(200);
        }
        throw new TimeoutException("grandchild never started");
    }

    private static bool Alive(int pid)
    {
        try { return !System.Diagnostics.Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }

    [Fact]
    public async Task StopKillsGrandchildrenEvenWhenTheirParentIsGone()
    {
        using var t = new TempState();
        var cfg = t.Config();
        var jm = new Jobs.JobManager(cfg, new WindowsPlatform(cfg), new Jobs.JobStore(cfg));
        var pidFile = Path.Combine(t.Dir, "gc.pid");
        Directory.CreateDirectory(t.Dir);
        var start = jm.Start(SpawnOrphan(t.Dir, pidFile), null, null, null, null);
        var grandchild = await WaitForPid(pidFile);
        try
        {
            Assert.True(Alive(grandchild));
            jm.Stop(start.JobId);
            for (var i = 0; i < 50 && Alive(grandchild); i++) await Task.Delay(100);
            Assert.False(Alive(grandchild));
        }
        finally
        {
            try { System.Diagnostics.Process.GetProcessById(grandchild).Kill(); } catch { }
        }
    }

    [Fact]
    public async Task TimedOutJobReportsExit124AndLeavesNoDescendants()
    {
        using var t = new TempState();
        var cfg = t.Config();
        var jm = new Jobs.JobManager(cfg, new WindowsPlatform(cfg), new Jobs.JobStore(cfg));
        var pidFile = Path.Combine(t.Dir, "gc.pid");
        Directory.CreateDirectory(t.Dir);
        var start = jm.Start(SpawnOrphan(t.Dir, pidFile), null, null, 4, null);
        var grandchild = await WaitForPid(pidFile);
        try
        {
            var done = await jm.WaitAsync(start.JobId, null, 60, null, default);
            Assert.Equal("timed-out", done.State);
            Assert.Equal(124, done.ExitCode);
            for (var i = 0; i < 100 && Alive(grandchild); i++) await Task.Delay(100);
            Assert.False(Alive(grandchild));
        }
        finally
        {
            try { System.Diagnostics.Process.GetProcessById(grandchild).Kill(); } catch { }
        }
    }
}
