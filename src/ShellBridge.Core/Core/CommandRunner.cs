using System.ComponentModel;
using System.Diagnostics;
using ShellBridge.Config;
using ShellBridge.Platform;

namespace ShellBridge.Core;

/// <summary>Runs one synchronous command with a timeout, a capped output tail and whole-tree kill.</summary>
public sealed class CommandRunner(ShellPlatform platform, ShellBridgeConfig config)
{
    private static readonly TimeSpan PumpGrace = TimeSpan.FromMilliseconds(1500);

    public int ClampTimeout(int? requested) =>
        Math.Clamp(requested ?? config.DefaultTimeout, 1, config.MaxTimeout);

    public async Task<ShellResult> RunAsync(
        string command, string? cwd, int? timeoutSeconds, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (platform.CheckAvailable() is { } unavailable) return Failure(unavailable, sw);
        if (!string.IsNullOrEmpty(cwd) && !Directory.Exists(cwd)) return Failure($"Working directory not found: {cwd}", sw);

        var timeout = TimeSpan.FromSeconds(ClampTimeout(timeoutSeconds));
        PreparedProcess prepared;
        try { prepared = platform.PrepareSync(command, cwd, env); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failure(ex.Message, sw);
        }

        try
        {
            using var process = new Process { StartInfo = prepared.StartInfo };
            try { process.Start(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return Failure($"Failed to start the shell: {ex.Message}", sw);
            }
            platform.OnSyncStarted(process);
            using var syncScope = new SyncScope(platform, process);

            try { process.StandardInput.Close(); } catch (IOException) { }

            var stdout = new TailBuffer(config.OutputCap);
            var stderr = new TailBuffer(config.OutputCap);
            using var pumpCts = new CancellationTokenSource();
            var pumps = Task.WhenAll(
                Pump(process.StandardOutput, stdout, pumpCts.Token),
                Pump(process.StandardError, stderr, pumpCts.Token));

            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, ct);
            var timedOut = false;
            try
            {
                await process.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException)
            {
                platform.KillSyncTree(process);
                if (!timeoutCts.IsCancellationRequested) throw;
                timedOut = true;
                await WaitQuietly(process);
            }

            if (await Task.WhenAny(pumps, Task.Delay(PumpGrace, CancellationToken.None)) != pumps)
            {
                // A background grandchild may still hold the pipes open; keep what we have.
                pumpCts.Cancel();
            }
            await pumps.ContinueWith(_ => { }, TaskScheduler.Default);

            int? exit = null;
            try { exit = process.HasExited ? process.ExitCode : null; } catch (InvalidOperationException) { }
            var (oBudget, eBudget) = TextCap.SplitBudget(stdout.Retained, stderr.Retained, config.OutputCap);
            var o = stdout.Snapshot(oBudget);
            var e = stderr.Snapshot(eBudget);
            return new ShellResult(o.Text, e.Text, timedOut ? null : exit, timedOut, sw.ElapsedMilliseconds,
                o.Truncated, e.Truncated, o.TotalChars, e.TotalChars);
        }
        finally
        {
            prepared.Cleanup();
        }
    }

    private sealed class SyncScope(ShellPlatform platform, Process process) : IDisposable
    {
        public void Dispose() => platform.OnSyncFinished(process);
    }

    private static async Task WaitQuietly(Process p)
    {
        try { await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token); }
        catch (OperationCanceledException) { }
    }

    private static async Task Pump(StreamReader reader, TailBuffer buffer, CancellationToken ct)
    {
        var chunk = new char[8192];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(chunk.AsMemory(), ct)) > 0) buffer.Append(chunk.AsSpan(0, n));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private static ShellResult Failure(string message, Stopwatch sw) =>
        new("", "", null, false, sw.ElapsedMilliseconds, false, false, 0, 0, message);
}
