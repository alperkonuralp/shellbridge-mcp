using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Tests;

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

public class JobDeadlineTests
{
    private sealed class FakePlatform : ShellPlatform
    {
        public int Kills;
        public override string Target => "windows";
        public override string SyncToolName => "pwsh";
        public override string? CheckAvailable() => null;
        public override PreparedProcess PrepareSync(string command, string? cwd, IReadOnlyDictionary<string, string>? env) => throw new NotSupportedException();
        public override void KillSyncTree(System.Diagnostics.Process process) { }
        public override JobLaunchResult LaunchJob(JobLaunchRequest request) => new(4242, 0, null);
        public override void DeallocateRange(string path, long offset, long length) { }
        public override bool IsJobAlive(JobMeta meta) => Kills == 0;
        public override void KillJob(JobMeta meta) => Kills++;
    }

    private static (JobManager Jobs, JobStore Store, FakePlatform Platform, string Id, TempState T) Started(int maxRuntime)
    {
        var t = new TempState();
        var cfg = t.Config();
        var p = new FakePlatform();
        var store = new JobStore(cfg);
        var jobs = new JobManager(cfg, p, store);
        return (jobs, store, p, jobs.Start("x", null, null, maxRuntime, null).JobId, t);
    }

    private static void Age(JobStore store, string id, TimeSpan by)
    {
        var meta = store.TryLoad(id)!;
        meta.StartedAtUtc = DateTimeOffset.UtcNow - by;
        store.Save(meta);
    }

    [Fact]
    public void ServerLeavesTheDeadlineToTheWrapperDuringTheGrace()
    {
        var (jobs, store, p, id, t) = Started(60);
        using var _ = t;
        Age(store, id, TimeSpan.FromSeconds(65));
        jobs.EnforceAllDeadlines();
        Assert.Equal(0, p.Kills);
        Assert.Equal("running", jobs.Status(id).State);
    }

    [Fact]
    public void BackstopKillsLateAndAlwaysReportsExit124()
    {
        var (jobs, store, p, id, t) = Started(60);
        using var _ = t;
        Age(store, id, TimeSpan.FromSeconds(60) + JobManager.DeadlineBackstopGrace + TimeSpan.FromSeconds(5));
        jobs.EnforceAllDeadlines();
        Assert.Equal(1, p.Kills);
        var s = jobs.Status(id);
        Assert.Equal("timed-out", s.State);
        Assert.Equal(124, s.ExitCode);
    }

    [Fact]
    public void WrapperTimeoutMarkerAlsoMeansExit124()
    {
        var (jobs, store, _, id, t) = Started(60);
        using var _t = t;
        File.WriteAllText(Path.Combine(store.DirOf(id), JobFiles.TimedOutMarker), "1");
        store.WriteExitIfMissing(id, 1);
        var s = jobs.Status(id);
        Assert.Equal("timed-out", s.State);
        Assert.Equal(124, s.ExitCode);
    }

    [Fact]
    public void RecordWithoutPidIsLostOnceTheStartGraceIsOver()
    {
        var (jobs, store, _, id, t) = Started(60);
        using var _t = t;
        var meta = store.TryLoad(id)!;
        meta.Pid = 0;
        meta.StartedAtUtc = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5);
        store.Save(meta);
        Assert.Equal("lost", jobs.Status(id).State);
    }
}
