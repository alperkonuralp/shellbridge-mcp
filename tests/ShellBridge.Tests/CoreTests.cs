using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Tests;

public sealed class TempState : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "sbtest-" + Guid.NewGuid().ToString("N")[..8]);
    public ShellBridgeConfig Config(int cap = 30_000, int retentionDays = 7) =>
        new() { StateDir = Dir, OutputCap = cap, RetentionDays = retentionDays };
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
}

public class TextCapTests
{
    [Fact]
    public void ShortTextIsUntouched()
    {
        var r = TextCap.Cap("hello", 10);
        Assert.False(r.Truncated);
        Assert.Equal("hello", r.Text);
    }

    [Fact]
    public void LongTextKeepsTailAndReportsTotal()
    {
        var r = TextCap.Cap(new string('a', 100) + "END", 10);
        Assert.True(r.Truncated);
        Assert.Equal(103, r.TotalChars);
        Assert.EndsWith("aaaaaaaEND", r.Text);
        Assert.Contains("truncated", r.Text);
    }

    [Fact]
    public void NeverSplitsSurrogatePair()
    {
        var r = TextCap.Cap("xx" + string.Concat(Enumerable.Repeat("😀", 5)), 5);
        Assert.DoesNotContain('\uFFFD', r.Text);
        var tail = r.Text[(r.Text.IndexOf('\n') + 1)..];
        Assert.True(char.IsHighSurrogate(tail[0]));
    }

    [Fact]
    public void TailBufferCountsEverything()
    {
        var b = new TailBuffer(10);
        for (var i = 0; i < 100; i++) b.Append("0123456789");
        var s = b.Snapshot();
        Assert.Equal(1000, s.TotalChars);
        Assert.True(s.Truncated);
    }
}

public class OutputBudgetTests
{
    [Theory]
    [InlineData(100, 100, 300, 100, 100)]
    [InlineData(10, 500, 100, 10, 90)]
    [InlineData(500, 10, 100, 90, 10)]
    [InlineData(500, 500, 100, 50, 50)]
    public void SplitBudgetNeverExceedsTotal(int a, int b, int total, int expA, int expB)
    {
        var (x, y) = TextCap.SplitBudget(a, b, total);
        Assert.Equal((expA, expB), (x, y));
        Assert.True(x + y <= Math.Max(total, a + b));
    }

    [Fact]
    public void SnapshotLimitKeepsTail()
    {
        var b = new TailBuffer(100);
        b.Append(new string('a', 50) + "END");
        var s = b.Snapshot(5);
        Assert.True(s.Truncated);
        Assert.EndsWith("aaEND", s.Text);
    }

    [Fact]
    public void JsonKeepsNonAsciiAndApostropheUnescaped()
    {
        var json = ShellBridgeJson.Serialize(new ShellResult("ışçğü 'x' 😀", "", 0, false, 1, false, false, 1, 0),
            ShellBridgeJson.Default.ShellResult);
        Assert.Contains("ışçğü 'x' 😀", json);
        Assert.DoesNotContain("\\u", json);
    }
}

public class ConfigTests
{
    [Fact]
    public void EnvOverridesFileOverridesDefault()
    {
        using var t = new TempState();
        Directory.CreateDirectory(t.Dir);
        var file = Path.Combine(t.Dir, "c.json");
        File.WriteAllText(file, """{"outputCap": 111, "retentionDays": 3, "disabledTools": ["job_stop"]}""");
        var env = new Dictionary<string, string>
        {
            ["SHELLBRIDGE_CONFIG"] = file, ["SHELLBRIDGE_STATE_DIR"] = t.Dir, ["SHELLBRIDGE_OUTPUT_CAP"] = "222",
        };
        var cfg = ShellBridgeConfig.Load(k => env.GetValueOrDefault(k), _ => { });
        Assert.Equal(222, cfg.OutputCap);
        Assert.Equal(3, cfg.RetentionDays);
        Assert.False(cfg.IsToolEnabled("job_stop"));
        Assert.True(cfg.IsToolEnabled("job_start"));
        Assert.Equal(ShellBridgeConfig.DefaultTimeoutSeconds, cfg.DefaultTimeout);
    }

    [Fact]
    public void BrokenConfigWarnsAndFallsBack()
    {
        using var t = new TempState();
        Directory.CreateDirectory(t.Dir);
        var file = Path.Combine(t.Dir, "c.json");
        File.WriteAllText(file, "{not json");
        var warned = false;
        var env = new Dictionary<string, string> { ["SHELLBRIDGE_CONFIG"] = file, ["SHELLBRIDGE_STATE_DIR"] = t.Dir };
        var cfg = ShellBridgeConfig.Load(k => env.GetValueOrDefault(k), _ => warned = true);
        Assert.True(warned);
        Assert.Equal(ShellBridgeConfig.DefaultOutputCap, cfg.OutputCap);
    }
}

public class RunnerAndJobTests
{
    private static string Cmd(string posix, string pwsh) => OperatingSystem.IsWindows() ? pwsh : posix;

    private static (ShellBridgeConfig, ShellPlatform) Setup(TempState t, int cap = 30_000)
    {
        var cfg = t.Config(cap);
        return (cfg, ShellPlatform.Create(cfg));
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
}
