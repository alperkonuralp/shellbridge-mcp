using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Tests;

/// <summary>
/// Behaviour every platform must have, run against the platform's real native shell. Compiled into each platform
/// test project (Windows.Tests, Linux.Tests), which supplies the platform and the commands.
/// </summary>
public abstract class PlatformContractTests
{
    protected abstract ShellPlatform CreatePlatform(ShellBridgeConfig config);
    protected abstract string Cmd(string posix, string pwsh);

    private (ShellBridgeConfig, ShellPlatform) Setup(TempState t, int cap = 30_000)
    {
        var cfg = t.Config(cap);
        return (cfg, CreatePlatform(cfg));
    }

    [Fact]
    public async Task SyncRunReportsStdoutStderrAndExitCode()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var r = await new CommandRunner(p, cfg).RunAsync(
            Cmd("echo out; echo err >&2; exit 3", "'out'; [Console]::Error.WriteLine('err'); exit 3"), null, 20, null, default);
        Assert.Equal(3, r.ExitCode);
        Assert.Contains("out", r.Stdout);
        Assert.Contains("err", r.Stderr);
        Assert.False(r.TimedOut);
    }

    [Fact]
    public async Task SyncRunPreservesQuotesAndMultibyte()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var r = await new CommandRunner(p, cfg).RunAsync(
            Cmd("printf '%s' \"it's \\\"x\\\" ğüşıöç\"", "[Console]::Out.Write(\"it's \"\"x\"\" ğüşıöç\")"), null, 20, null, default);
        Assert.Equal("it's \"x\" ğüşıöç", r.Stdout);
    }

    [Fact]
    public async Task TimeoutKillsAndFlags()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var r = await new CommandRunner(p, cfg).RunAsync(Cmd("sleep 97", "Start-Sleep 97"), null, 2, null, default);
        Assert.True(r.TimedOut);
        Assert.True(r.DurationMs < 10_000);
    }

    [Fact]
    public async Task BadWorkingDirectoryIsAnError()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var r = await new CommandRunner(p, cfg).RunAsync("echo hi", Path.Combine(t.Dir, "nope"), 5, null, default);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task JobLifecycleCursorAndExitCode()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var jm = new JobManager(cfg, p, new JobStore(cfg));
        var start = jm.Start(Cmd("echo one; sleep 1; echo two; exit 7", "'one'; Start-Sleep 1; 'two'; exit 7"), null, null, null, "t");
        var w = await jm.WaitAsync(start.JobId, "two", 30, "0", default);
        Assert.True(w.Matched);
        var done = await jm.WaitAsync(start.JobId, null, 30, null, default);
        Assert.Equal("exited", done.State);
        Assert.Equal(7, done.ExitCode);
        var o1 = jm.Output(start.JobId, null, "0", null);
        Assert.Contains("one", o1.Output);
        var o2 = jm.Output(start.JobId, null, o1.Cursor, null);
        Assert.Equal("", o2.Output);
        Assert.Contains("two", jm.Output(start.JobId, 1, null, "tw").Output);
    }

    [Fact]
    public void UnknownAndMalformedIdsAreRejected()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var jm = new JobManager(cfg, p, new JobStore(cfg));
        Assert.Throws<JobException>(() => jm.Status("deadbeef"));
        Assert.Throws<JobException>(() => jm.Status("../../etc"));
        Assert.False(JobStore.IsValidId("../x"));
    }

    [Fact]
    public void InvalidRegexIsAClearError()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var jm = new JobManager(cfg, p, new JobStore(cfg));
        var s = jm.Start(Cmd("echo a", "'a'"), null, null, null, null);
        Assert.Throws<JobException>(() => jm.Output(s.JobId, null, null, "(unclosed"));
    }

    [Fact]
    public async Task StopKillsJob()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var jm = new JobManager(cfg, p, new JobStore(cfg));
        var s = jm.Start(Cmd("sleep 96", "Start-Sleep 96"), null, null, null, null);
        await Task.Delay(500);
        Assert.Equal("killed", jm.Stop(s.JobId).State);
    }

    [Fact]
    public async Task RetentionRemovesOldFinishedJobsOnly()
    {
        using var t = new TempState();
        var (cfg, p) = Setup(t);
        var jm = new JobManager(cfg, p, new JobStore(cfg));
        var s = jm.Start(Cmd("true", "$null"), null, null, null, null);
        await jm.WaitAsync(s.JobId, null, 20, null, default);
        Assert.Equal(0, jm.CleanupExpired());
        var cfg0 = t.Config(retentionDays: 0);
        await Task.Delay(50);
        Assert.Equal(1, new JobManager(cfg0, p, new JobStore(cfg0)).CleanupExpired());
    }

    [Fact]
    public async Task JobOutputLogKeepsOnlyTheTailAndCursorsStayValid()
    {
        using var t = new TempState();
        var cfg = t.Config(maxJobOutputBytes: 20_000);
        var jm = new JobManager(cfg, CreatePlatform(cfg), new JobStore(cfg));
        var start = jm.Start(
            Cmd("i=0; while [ $i -lt 4000 ]; do echo line-$i-xxxxxxxxxxxxxxxxxxxx; i=$((i+1)); done; echo THE-END",
                "1..4000 | ForEach-Object { \"line-$_-xxxxxxxxxxxxxxxxxxxx\" }; 'THE-END'"), null, null, null, "t");
        var done = await jm.WaitAsync(start.JobId, null, 60, null, default);
        Assert.Equal("exited", done.State);

        var store = new JobStore(cfg);
        var length = store.OutputLength(start.JobId);
        Assert.True(length > 100_000);
        jm.EnforceOutputCap(start.JobId);

        Assert.True(store.ReadTrimmed(start.JobId) >= length - 10_000 - 1);
        var all = jm.Output(start.JobId, null, "0", null);
        Assert.True(all.Truncated);
        Assert.Contains("THE-END", all.Output);
        Assert.DoesNotContain("line-1-", all.Output);
        Assert.Equal(length.ToString(), all.Cursor);
    }
}
