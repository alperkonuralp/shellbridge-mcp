using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Linux;

public sealed class LinuxPlatform : ShellPlatform
{
    private const string Wrapper = """
        out=$1; ex=$2; max=$3; cmd=$4
        exec </dev/null >>"$out" 2>&1
        trap '' HUP
        trap : TERM
        if [ "$max" -gt 0 ]; then timeout -k 5 "$max" bash -lc "$cmd"; else bash -lc "$cmd"; fi
        rc=$?
        ( umask 077; printf '%s' "$rc" > "$ex.tmp" ) && mv "$ex.tmp" "$ex"
        """;

    public override string Target => "wsl";
    public override string SyncToolName => "wsl_bash";

    public override string? CheckAvailable() =>
        File.Exists("/bin/bash") || File.Exists("/usr/bin/bash") ? null : "bash was not found on this system.";

    public override PreparedProcess PrepareSync(string command, string? cwd, IReadOnlyDictionary<string, string>? env)
    {
        // setsid makes the child a session leader so the whole tree can be killed by session id.
        var psi = new ProcessStartInfo("setsid");
        psi.ArgumentList.Add("bash");
        psi.ArgumentList.Add("-l");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        ConfigureRedirects(psi);
        if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
        ApplyEnvironment(psi, env);
        return new PreparedProcess(psi, () => { });
    }

    public override void KillSyncTree(Process process)
    {
        try { ProcFs.KillSession(process.Id, graceMs: 1000); } catch { /* best effort */ }
        try { if (!process.HasExited) process.Kill(); } catch { /* already gone */ }
    }

    public override JobLaunchResult LaunchJob(JobLaunchRequest r)
    {
        var psi = new ProcessStartInfo("setsid");
        psi.ArgumentList.Add("/bin/sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(Wrapper);
        psi.ArgumentList.Add("shellbridge-job");
        psi.ArgumentList.Add(Path.Combine(r.JobDir, "out.log"));
        psi.ArgumentList.Add(Path.Combine(r.JobDir, "exit"));
        psi.ArgumentList.Add((r.MaxRuntimeSeconds ?? 0).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(r.Command);
        ConfigureRedirects(psi);
        if (!string.IsNullOrEmpty(r.WorkingDirectory)) psi.WorkingDirectory = r.WorkingDirectory;
        ApplyEnvironment(psi, r.Environment);

        var p = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the job process.");
        try { p.StandardInput.Close(); } catch { /* ignore */ }
        var pid = p.Id;
        // Reap the wrapper when it ends so it does not linger as a zombie while this server lives.
        _ = p.WaitForExitAsync().ContinueWith(_ => p.Dispose(), TaskScheduler.Default);

        var stat = ProcFs.ReadStat(pid);
        return new JobLaunchResult(pid, stat?.StartTicks ?? 0, ProcFs.ReadBootId());
    }

    public override void DeallocateRange(string path, long offset, long length)
    {
        if (length <= 0) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        const int FallocKeepSize = 0x01, FallocPunchHole = 0x02;
        if (ProcFs.Fallocate((int)fs.SafeFileHandle.DangerousGetHandle(), FallocKeepSize | FallocPunchHole, offset, length) != 0)
            throw new IOException("fallocate(PUNCH_HOLE) failed (errno " + Marshal.GetLastPInvokeError() + ").");
    }

    public override bool IsJobAlive(JobMeta meta)
    {
        if (meta.BootId is not null && ProcFs.ReadBootId() is { } boot && boot != meta.BootId) return false;
        var stat = ProcFs.ReadStat(meta.Pid);
        if (stat is null || stat.Value.State == 'Z') return false;
        return meta.PidStartTicks == 0 || stat.Value.StartTicks == meta.PidStartTicks;
    }

    public override void KillJob(JobMeta meta) => ProcFs.KillSession(meta.Pid, graceMs: 3000);
}

internal readonly record struct ProcStat(char State, int PPid, int PGrp, int Session, long StartTicks);

internal static partial class ProcFs
{
    private const int SigTerm = 15, SigKill = 9;

    [LibraryImport("libc", EntryPoint = "fallocate", SetLastError = true)]
    internal static partial int Fallocate(int fd, int mode, long offset, long len);

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int sig);

    public static string? ReadBootId()
    {
        try { return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(); }
        catch { return null; }
    }

    public static ProcStat? ReadStat(int pid)
    {
        try
        {
            var text = File.ReadAllText($"/proc/{pid}/stat");
            var close = text.LastIndexOf(')');
            if (close < 0) return null;
            var f = text[(close + 2)..].Split(' ');
            // f[0]=state f[1]=ppid f[2]=pgrp f[3]=session ... f[19]=starttime
            return new ProcStat(f[0][0], int.Parse(f[1], CultureInfo.InvariantCulture), int.Parse(f[2], CultureInfo.InvariantCulture),
                int.Parse(f[3], CultureInfo.InvariantCulture), long.Parse(f[19], CultureInfo.InvariantCulture));
        }
        catch { return null; }
    }

    public static List<int> SessionMembers(int sid)
    {
        var result = new List<int>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            var s = ReadStat(pid);
            if (s is { } st && st.Session == sid && st.State != 'Z') result.Add(pid);
        }
        return result;
    }

    /// <summary>SIGTERM every live process of session <paramref name="sid"/>, then SIGKILL stragglers.</summary>
    public static void KillSession(int sid, int graceMs)
    {
        var members = SessionMembers(sid);
        if (members.Count == 0) return;
        foreach (var pid in members) Kill(pid, SigTerm);

        var deadline = Environment.TickCount64 + graceMs;
        while (Environment.TickCount64 < deadline)
        {
            if (SessionMembers(sid).Count == 0) return;
            Thread.Sleep(50);
        }
        // Repeat: children may have forked between scans.
        for (var i = 0; i < 5; i++)
        {
            var left = SessionMembers(sid);
            if (left.Count == 0) return;
            foreach (var pid in left) Kill(pid, SigKill);
            Thread.Sleep(50);
        }
    }
}
