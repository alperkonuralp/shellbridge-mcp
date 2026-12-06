using System.Diagnostics;
using ShellBridge.Config;
using ShellBridge.Jobs;

namespace ShellBridge.Platform;

public sealed record PreparedProcess(ProcessStartInfo StartInfo, Action Cleanup);

public sealed record JobLaunchRequest(
    string JobDir,
    string Command,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string>? Environment,
    int? MaxRuntimeSeconds);

public sealed record JobLaunchResult(int Pid, long PidStartTicks, string? BootId);

/// <summary>Everything that differs between the Windows and the WSL/Linux instance.</summary>
public abstract class ShellPlatform
{
    /// <summary>"windows" or "wsl".</summary>
    public abstract string Target { get; }
    /// <summary>Name of the synchronous command tool: "pwsh" or "wsl_bash".</summary>
    public abstract string SyncToolName { get; }

    /// <summary>Null when usable, otherwise a human-readable reason (e.g. pwsh not found).</summary>
    public abstract string? CheckAvailable();

    public abstract PreparedProcess PrepareSync(string command, string? cwd, IReadOnlyDictionary<string, string>? env);

    /// <summary>Kills a synchronous child and everything it spawned.</summary>
    public abstract void KillSyncTree(Process process);

    /// <summary>Called right after a synchronous child started (e.g. to place it in a kill group). Default: nothing.</summary>
    public virtual void OnSyncStarted(Process process) { }

    /// <summary>Called when a synchronous run is over, whatever the outcome. Default: nothing.</summary>
    public virtual void OnSyncFinished(Process process) { }

    /// <summary>Removes leftovers of crashed runs (e.g. temp scripts). Default: nothing.</summary>
    public virtual void CleanupStaleTemp() { }

    public abstract JobLaunchResult LaunchJob(JobLaunchRequest request);

    /// <summary>
    /// Releases the disk space of <c>[offset, offset + length)</c> of a file another process may still be appending to,
    /// without changing the file size or any offset (the range reads back as zeros). Used to keep only the tail of a job log.
    /// </summary>
    public abstract void DeallocateRange(string path, long offset, long length);

    public abstract bool IsJobAlive(JobMeta meta);

    /// <summary>Kills the job's whole process tree; returns once it is gone or the grace period elapsed.</summary>
    public abstract void KillJob(JobMeta meta);

    protected static void ApplyEnvironment(ProcessStartInfo psi, IReadOnlyDictionary<string, string>? env)
    {
        if (env is null) return;
        foreach (var (k, v) in env) psi.Environment[k] = v;
    }

    protected static void ConfigureRedirects(ProcessStartInfo psi)
    {
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = new System.Text.UTF8Encoding(false);
        psi.StandardErrorEncoding = new System.Text.UTF8Encoding(false);
        psi.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
    }
}
