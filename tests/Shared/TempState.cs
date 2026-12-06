using ShellBridge.Config;

namespace ShellBridge.Tests;

public sealed class TempState : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "sbtest-" + Guid.NewGuid().ToString("N")[..8]);
    public ShellBridgeConfig Config(int cap = 30_000, int retentionDays = 7, int maxJobOutputBytes = ShellBridgeConfig.DefaultMaxJobOutputBytes) =>
        new() { StateDir = Dir, OutputCap = cap, RetentionDays = retentionDays, MaxJobOutputBytes = maxJobOutputBytes };
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
}
