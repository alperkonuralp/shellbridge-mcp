using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Platform;

namespace ShellBridge.Jobs;

public sealed record JobState(string State, int? ExitCode, DateTimeOffset? EndedUtc);

public sealed class JobException(string message) : Exception(message);

public sealed class JobManager(ShellBridgeConfig config, ShellPlatform platform, JobStore store)
{
    private const int DefaultLines = 50, MaxLines = 5000;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    /// <summary>How long a record without a pid may exist while the job is being launched.</summary>
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(30);
    /// <summary>
    /// The job's own wrapper is the only owner of a normal timeout. The server steps in only this long after the
    /// deadline, i.e. when the wrapper evidently failed, so the two can never race.
    /// </summary>
    public static readonly TimeSpan DeadlineBackstopGrace = TimeSpan.FromSeconds(10);
    private const int TimedOutExitCode = 124;

    public JobStartResult Start(string command, string? cwd, IReadOnlyDictionary<string, string>? env, int? maxRuntimeSeconds, string? label)
    {
        if (platform.CheckAvailable() is { } unavailable) throw new JobException(unavailable);
        if (string.IsNullOrWhiteSpace(command)) throw new JobException("command must not be empty.");
        if (!string.IsNullOrEmpty(cwd) && !Directory.Exists(cwd)) throw new JobException($"Working directory not found: {cwd}");
        if (maxRuntimeSeconds is <= 0) throw new JobException("maxRuntimeSeconds must be positive.");

        var id = store.CreateJobDir();
        try
        {
            var started = DateTimeOffset.UtcNow;
            // Persist first: a crash between launching and saving must not leave a running process without a record.
            var meta = new JobMeta
            {
                Id = id, Label = label, Target = platform.Target, Command = command, Cwd = cwd,
                StartedAtUtc = started, MaxRuntimeSeconds = maxRuntimeSeconds,
            };
            store.Save(meta);
            var launch = platform.LaunchJob(new JobLaunchRequest(store.DirOf(id), command, cwd, env, maxRuntimeSeconds));
            meta.Pid = launch.Pid;
            meta.PidStartTicks = launch.PidStartTicks;
            meta.BootId = launch.BootId;
            store.Save(meta);
            return new JobStartResult(id, JobStates.Running, platform.Target, Iso(started), "0", label);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            store.Delete(id);
            throw new JobException($"Failed to start the job: {ex.Message}");
        }
    }

    public JobMeta Require(string? id)
    {
        if (!JobStore.IsValidId(id)) throw new JobException($"'{id}' is not a valid job id (expected 8 hex characters). Call job_status without an id to list jobs.");
        return store.TryLoad(id!) ?? throw new JobException($"Job '{id}' was not found. It may have expired (retention is {config.RetentionDays} days). Call job_status without an id to list jobs.");
    }

    public JobState GetState(JobMeta meta)
    {
        var exit = store.ReadExit(meta.Id);
        if (exit is null)
        {
            // pid 0: saved but not launched (yet), or the server died in between.
            if (meta.Pid <= 0)
            {
                return DateTimeOffset.UtcNow - meta.StartedAtUtc < StartGrace
                    ? new JobState(JobStates.Running, null, null)
                    : new JobState(JobStates.Lost, null, null);
            }
            if (platform.IsJobAlive(meta)) return new JobState(JobStates.Running, null, null);
            exit = store.ReadExit(meta.Id);
        }

        if (exit is { } e)
        {
            if (meta.StopRequested) return new JobState(JobStates.Killed, e.Code, e.EndedUtc);
            if (meta.TimedOutByServer || File.Exists(Path.Combine(store.DirOf(meta.Id), JobFiles.TimedOutMarker)))
                return new JobState(JobStates.TimedOut, TimedOutExitCode, e.EndedUtc);
            if (meta.MaxRuntimeSeconds > 0 && e.Code == TimedOutExitCode && platform.Target == "wsl")
                return new JobState(JobStates.TimedOut, e.Code, e.EndedUtc);
            return new JobState(JobStates.Exited, e.Code, e.EndedUtc);
        }

        if (meta.StopRequested) return new JobState(JobStates.Killed, null, null);
        if (meta.TimedOutByServer) return new JobState(JobStates.TimedOut, TimedOutExitCode, null);
        return new JobState(JobStates.Lost, null, null);
    }

    public JobStatusResult Status(string id)
    {
        var meta = Require(id);
        EnforceDeadline(meta);
        var s = GetState(meta);
        var end = s.EndedUtc ?? DateTimeOffset.UtcNow;
        return new JobStatusResult(meta.Id, meta.Label, meta.Target, s.State, s.ExitCode, Iso(meta.StartedAtUtc),
            Math.Round(Math.Max(0, (end - meta.StartedAtUtc).TotalSeconds), 1), store.OutputLength(meta.Id),
            meta.Command, meta.Cwd, meta.MaxRuntimeSeconds);
    }

    public JobListResult List(int limit = 20)
    {
        var jobs = store.ListAll().OrderByDescending(m => m.StartedAtUtc).Take(Math.Clamp(limit, 1, 200))
            .Select(m =>
            {
                EnforceDeadline(m);
                return new JobSummary(m.Id, m.Label, m.Target, GetState(m).State, Iso(m.StartedAtUtc));
            }).ToList();
        return new JobListResult(jobs);
    }

    public JobOutputResult Output(string id, int? lines, string? cursor, string? filter)
    {
        var meta = Require(id);
        var regex = BuildRegex(filter);
        var state = GetState(meta);
        var length = store.OutputLength(meta.Id);
        string text;
        bool skipped;
        long next;

        if (cursor is not null)
        {
            (text, next, skipped) = ReadSince(meta.Id, ParseCursor(cursor), config.OutputCap);
            if (regex is not null) text = FilterLines(text, regex, takeLast: null);
        }
        else
        {
            var n = Math.Clamp(lines ?? DefaultLines, 1, MaxLines);
            (var raw, next, skipped) = ReadSince(meta.Id, Math.Max(0, length - (long)config.OutputCap * 4), config.OutputCap * 4);
            text = TakeLines(raw, regex, n);
        }

        var capped = TextCap.Cap(text, config.OutputCap);
        return new JobOutputResult(meta.Id, state.State, state.ExitCode, capped.Text, next.ToString(CultureInfo.InvariantCulture),
            capped.Truncated || skipped, length);
    }

    public async Task<JobWaitResult> WaitAsync(string id, string? pattern, int? timeoutSeconds, string? cursor, CancellationToken ct)
    {
        var meta = Require(id);
        var regex = BuildRegex(pattern);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds ?? config.WaitDefault, 1, config.WaitMax));
        var from = cursor is not null ? ParseCursor(cursor) : store.OutputLength(meta.Id);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var matched = false;

        while (true)
        {
            EnforceDeadline(meta);
            var state = GetState(meta);
            var (text, next, skipped) = ReadSince(meta.Id, from, config.OutputCap * 4);
            if (regex is not null) matched = SafeIsMatch(regex, text);

            var finished = state.State != JobStates.Running;
            var timedOut = !finished && !matched && sw.Elapsed >= timeout;
            if (finished || matched || timedOut)
            {
                var capped = TextCap.Cap(text, config.OutputCap);
                return new JobWaitResult(meta.Id, state.State, state.ExitCode, matched, timedOut,
                    Math.Round(sw.Elapsed.TotalSeconds, 1), capped.Text, next.ToString(CultureInfo.InvariantCulture),
                    capped.Truncated || skipped, store.OutputLength(meta.Id));
            }

            var remaining = timeout - sw.Elapsed;
            await Task.Delay(remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200), ct);
        }
    }

    public JobStopResult Stop(string id)
    {
        var meta = Require(id);
        var state = GetState(meta);
        if (state.State == JobStates.Running)
        {
            meta.StopRequested = true;
            store.Save(meta);
            platform.KillJob(meta);
            var deadline = Environment.TickCount64 + 5000;
            do
            {
                state = GetState(meta);
                if (state.State != JobStates.Running) break;
                Thread.Sleep(100);
            } while (Environment.TickCount64 < deadline);
        }
        return new JobStopResult(meta.Id, state.State, state.ExitCode);
    }

    /// <summary>
    /// maxRuntimeSeconds is enforced by the job wrapper on both platforms (timeout(1) on WSL, the PowerShell wrapper on
    /// Windows), so it holds while the server is down. On Windows the server also kills overdue jobs as a backstop
    /// (e.g. a wrapper that died), and does so at startup.
    /// </summary>
    public void EnforceDeadline(JobMeta meta)
    {
        if (platform.Target != "windows" || meta.MaxRuntimeSeconds is not > 0 || meta.TimedOutByServer || meta.StopRequested) return;
        if (DateTimeOffset.UtcNow - meta.StartedAtUtc <= TimeSpan.FromSeconds(meta.MaxRuntimeSeconds.Value) + DeadlineBackstopGrace) return;
        if (GetState(meta).State != JobStates.Running) return;
        meta.TimedOutByServer = true;
        store.Save(meta);
        platform.KillJob(meta);
        // Same outcome as the wrapper's own timeout: exit code 124.
        try { store.WriteExitIfMissing(meta.Id, TimedOutExitCode); } catch (IOException) { /* the wrapper just wrote it */ }
    }

    public void EnforceAllDeadlines()
    {
        foreach (var meta in store.ListUnfinished()) EnforceDeadline(meta);
    }

    /// <summary>
    /// Keeps a runaway job from filling the disk: once the log holds more than the configured cap, the oldest part is
    /// deallocated (the file keeps its size, so cursors stay valid) and roughly the last half cap remains.
    /// </summary>
    public void EnforceOutputCaps()
    {
        foreach (var meta in store.ListUnfinished()) EnforceOutputCap(meta.Id);
    }

    public void EnforceOutputCap(string id)
    {
        long cap = config.MaxJobOutputBytes;
        var length = store.OutputLength(id);
        var trimmed = store.ReadTrimmed(id);
        if (length - trimmed <= cap) return;
        var newTrimmed = length - cap / 2;
        try
        {
            platform.DeallocateRange(store.OutputPath(id), trimmed, newTrimmed - trimmed);
            store.WriteTrimmed(id, newTrimmed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"shellbridge: cannot trim output of job {id}: {ex.Message}");
        }
    }

    public int CleanupExpired()
    {
        var removed = 0;
        try { platform.CleanupStaleTemp(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromDays(config.RetentionDays);
        if (!Directory.Exists(config.JobsDir)) return 0;
        foreach (var dir in Directory.EnumerateDirectories(config.JobsDir))
        {
            var id = Path.GetFileName(dir);
            var meta = store.TryLoad(id);
            if (meta is null)
            {
                if (Directory.GetCreationTimeUtc(dir) < cutoff.UtcDateTime) { store.Delete(id); removed++; }
                continue;
            }
            var state = GetState(meta);
            if (state.State == JobStates.Running) continue;
            var ended = state.EndedUtc ?? LastWrite(id) ?? meta.StartedAtUtc;
            if (ended < cutoff) { store.Delete(id); removed++; }
        }
        return removed;
    }

    private DateTimeOffset? LastWrite(string id)
    {
        try { return new DateTimeOffset(File.GetLastWriteTimeUtc(store.OutputPath(id)), TimeSpan.Zero); }
        catch (IOException) { return null; }
    }

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static long ParseCursor(string cursor) =>
        long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var c)
            ? c : throw new JobException($"Invalid cursor '{cursor}'. Use the cursor value returned by a previous call.");

    private static Regex? BuildRegex(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return null;
        try { return new Regex(pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout); }
        catch (ArgumentException ex) { throw new JobException($"Invalid regular expression: {ex.Message}"); }
    }

    private static bool SafeIsMatch(Regex regex, string text)
    {
        try { return regex.IsMatch(text); }
        catch (RegexMatchTimeoutException) { throw new JobException("The regular expression took too long to evaluate; simplify it."); }
    }

    private static string TakeLines(string raw, Regex? regex, int n)
    {
        var lines = SplitLines(raw);
        if (regex is not null) lines = lines.Where(l => SafeIsMatch(regex, l)).ToList();
        return string.Join('\n', lines.Skip(Math.Max(0, lines.Count - n)));
    }

    private static string FilterLines(string text, Regex regex, int? takeLast)
    {
        var lines = SplitLines(text).Where(l => SafeIsMatch(regex, l)).ToList();
        if (takeLast is { } n) lines = lines.Skip(Math.Max(0, lines.Count - n)).ToList();
        return string.Join('\n', lines);
    }

    private static List<string> SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>
    /// Reads output from <paramref name="cursor"/> to the current end. If more than <paramref name="maxBytes"/>
    /// are pending, the oldest part is skipped. A trailing incomplete UTF-8 sequence is left for the next read.
    /// </summary>
    internal (string Text, long Next, bool Skipped) ReadSince(string id, long cursor, long maxBytes)
    {
        try
        {
            using var fs = new FileStream(store.OutputPath(id), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            if (cursor >= size) return ("", size, false);
            var start = cursor;
            var skipped = false;
            var trimmed = store.ReadTrimmed(id);
            if (start < trimmed) { start = Math.Min(trimmed, size); skipped = true; }
            if (size - start > maxBytes) { start = size - maxBytes; skipped = true; }
            if (start >= size) return ("", size, skipped);

            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[size - start];
            var read = 0;
            while (read < buf.Length)
            {
                var n = fs.Read(buf, read, buf.Length - read);
                if (n == 0) break;
                read += n;
            }

            var from = 0;
            if (skipped) while (from < read && (buf[from] & 0xC0) == 0x80) from++;
            var to = CompleteUtf8Length(buf, from, read);
            return (Encoding.UTF8.GetString(buf, from, to - from), start + to, skipped);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new JobException($"Output for job '{id}' is no longer available.");
        }
    }

    private static int CompleteUtf8Length(byte[] buf, int from, int end)
    {
        var i = end - 1;
        var continuation = 0;
        while (i >= from && (buf[i] & 0xC0) == 0x80 && continuation < 3) { i--; continuation++; }
        if (i < from) return from;
        var lead = buf[i];
        var need = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
        return need > continuation + 1 ? i : end;
    }
}
