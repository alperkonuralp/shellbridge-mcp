using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ShellBridge.Config;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Windows;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform(ShellBridgeConfig config) : ShellPlatform
{
    private string? _pwsh;
    private bool _resolved;

    public override string Target => "windows";
    public override string SyncToolName => "pwsh";

    public string? ResolvePwsh()
    {
        if (_resolved) return _pwsh;
        _resolved = true;
        if (!string.IsNullOrWhiteSpace(config.PwshPath))
        {
            _pwsh = File.Exists(config.PwshPath) ? config.PwshPath : null;
            return _pwsh;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "pwsh.exe");
                if (File.Exists(candidate)) return _pwsh = candidate;
            }
            catch (ArgumentException) { /* malformed PATH entry */ }
        }

        var pf = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
        var fallback = Path.Combine(pf, "PowerShell", "7", "pwsh.exe");
        return _pwsh = File.Exists(fallback) ? fallback : null;
    }

    public override string? CheckAvailable() => ResolvePwsh() is null
        ? "PowerShell 7 (pwsh.exe) was not found on PATH or in %ProgramFiles%\\PowerShell\\7. Install it from https://aka.ms/powershell or set SHELLBRIDGE_PWSH_PATH."
        : null;

    private static readonly string[] PwshArgs = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"];

    public override PreparedProcess PrepareSync(string command, string? cwd, IReadOnlyDictionary<string, string>? env)
    {
        var pwsh = ResolvePwsh() ?? throw new InvalidOperationException(CheckAvailable());
        Directory.CreateDirectory(config.TempDir);
        var script = Path.Combine(config.TempDir, Guid.NewGuid().ToString("N") + ".ps1");
        PowerShellScript.WriteCommandScript(script, command);

        var psi = new ProcessStartInfo(pwsh);
        foreach (var a in PwshArgs) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(script);
        ConfigureRedirects(psi);
        if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
        ApplyEnvironment(psi, env);
        return new PreparedProcess(psi, () => { try { File.Delete(script); } catch { /* ignore */ } });
    }

    public override void KillSyncTree(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }

    public override JobLaunchResult LaunchJob(JobLaunchRequest r)
    {
        var pwsh = ResolvePwsh() ?? throw new InvalidOperationException(CheckAvailable());
        var jobScript = Path.Combine(r.JobDir, "job.ps1");
        var wrapper = Path.Combine(r.JobDir, "run.ps1");
        var exitFile = Path.Combine(r.JobDir, "exit");
        PowerShellScript.WriteCommandScript(jobScript, r.Command);
        PowerShellScript.WriteJobWrapper(wrapper, pwsh, jobScript, exitFile,
            Path.Combine(r.JobDir, JobFiles.TimedOutMarker), r.MaxRuntimeSeconds);

        var cmdLine = $"\"{pwsh}\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{wrapper}\"";
        var pid = Native.StartDetached(pwsh, cmdLine, r.WorkingDirectory, BuildEnvironmentBlock(r.Environment),
            Path.Combine(r.JobDir, "out.log"));
        long ticks = 0;
        try
        {
            using var p = Process.GetProcessById(pid);
            ticks = p.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        return new JobLaunchResult(pid, ticks, null);
    }

    private static string? BuildEnvironmentBlock(IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is null || overrides.Count == 0) return null;
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (k, v) in overrides) vars[k] = v;
        var sb = new StringBuilder();
        foreach (var (k, v) in vars) sb.Append(k).Append('=').Append(v).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    public override bool IsJobAlive(JobMeta meta)
    {
        try
        {
            using var p = Process.GetProcessById(meta.Pid);
            if (p.HasExited) return false;
            return meta.PidStartTicks == 0 || p.StartTime.ToUniversalTime().Ticks == meta.PidStartTicks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    public override void KillJob(JobMeta meta)
    {
        try
        {
            using var p = Process.GetProcessById(meta.Pid);
            if (meta.PidStartTicks != 0 && p.StartTime.ToUniversalTime().Ticks != meta.PidStartTicks) return;
            p.Kill(entireProcessTree: true);
            p.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
    }

    private static partial class Native
    {
        private const uint CreateUnicodeEnvironment = 0x400, CreateNewProcessGroup = 0x200,
            CreateNoWindow = 0x08000000, CreateBreakawayFromJob = 0x01000000, StartfUseStdHandles = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public uint cb;
            public IntPtr lpReserved, lpDesktop, lpTitle;
            public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public ushort wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public uint dwProcessId, dwThreadId;
        }

        [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CreateProcess(string? app, char[] commandLine, IntPtr procAttrs, IntPtr threadAttrs,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string? cwd,
            ref StartupInfo si, out ProcessInformation pi);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseHandle(IntPtr handle);

        /// <summary>
        /// Starts a process detached from this server: no console, own process group, outside the parent's
        /// job object when permitted, stdout/stderr appended to <paramref name="logPath"/>.
        /// </summary>
        public static int StartDetached(string app, string commandLine, string? cwd, string? envBlock, string logPath)
        {
            using var log = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Inheritable);
            using var nul = new FileStream("NUL", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Inheritable);
            var envPtr = envBlock is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(envBlock);
            try
            {
                foreach (var breakaway in new[] { true, false })
                {
                    var si = new StartupInfo
                    {
                        cb = (uint)Marshal.SizeOf<StartupInfo>(),
                        dwFlags = StartfUseStdHandles,
                        hStdInput = nul.SafeFileHandle.DangerousGetHandle(),
                        hStdOutput = log.SafeFileHandle.DangerousGetHandle(),
                        hStdError = log.SafeFileHandle.DangerousGetHandle(),
                    };
                    var flags = CreateNoWindow | CreateNewProcessGroup | CreateUnicodeEnvironment | (breakaway ? CreateBreakawayFromJob : 0);
                    var buffer = (commandLine + "\0").ToCharArray();
                    if (CreateProcess(app, buffer, IntPtr.Zero, IntPtr.Zero, true, flags, envPtr, cwd, ref si, out var pi))
                    {
                        CloseHandle(pi.hThread);
                        CloseHandle(pi.hProcess);
                        return (int)pi.dwProcessId;
                    }

                    var error = Marshal.GetLastWin32Error();
                    if (!breakaway || error != 5 /* ACCESS_DENIED: job forbids breakaway */)
                        throw new Win32Exception(error);
                }
                throw new InvalidOperationException("unreachable");
            }
            finally
            {
                if (envPtr != IntPtr.Zero) Marshal.FreeHGlobal(envPtr);
            }
        }
    }
}
