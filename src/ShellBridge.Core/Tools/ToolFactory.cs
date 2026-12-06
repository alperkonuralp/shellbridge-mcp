using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ShellBridge.Audit;
using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Jobs;
using ShellBridge.Platform;

namespace ShellBridge.Tools;

/// <summary>Builds the MCP tools exposed by this instance. Descriptions steer the model and are part of the product.</summary>
public sealed class ToolFactory(
    ShellBridgeConfig config, ShellPlatform platform, CommandRunner runner, JobManager jobs, AuditLog audit)
{
    private bool IsWindows => platform.Target == "windows";
    private string Env => IsWindows ? "[Windows]" : "[WSL]";

    public static string[] AllToolNames(ShellPlatform platform) =>
        [platform.SyncToolName, "job_start", "job_status", "job_output", "job_wait", "job_stop"];

    public IReadOnlyList<McpServerTool> Create()
    {
        var tools = new List<McpServerTool>();
        void Add(string name, McpServerTool tool) { if (config.IsToolEnabled(name)) tools.Add(tool); }

        Add(platform.SyncToolName, CreateShellTool());
        Add("job_start", CreateJobStart());
        Add("job_status", CreateJobStatus());
        Add("job_output", CreateJobOutput());
        Add("job_wait", CreateJobWait());
        Add("job_stop", CreateJobStop());
        return tools;
    }

    private McpServerTool CreateShellTool()
    {
        var cap = config.OutputCap;
        var description = IsWindows
            ? $"[Windows] Run a PowerShell 7 (pwsh) command on the Windows host and wait for it to finish. Use this for Windows paths (C:\\...), Windows programs and the Windows file system. " +
              "For anything that lives in WSL/Linux, use the WSL server's wsl_bash tool instead; never call wsl.exe from here when that tool is available. " +
              "Send the command exactly as you would type it in a terminal: it is delivered to PowerShell untouched, so quotes, $variables, backticks, here-strings, multi-line scripts and non-ASCII text all work. Do not base64-encode or escape it. All I/O is UTF-8. " +
              $"Returns stdout, stderr, exitCode, durationMs, timedOut and truncation flags; output is capped at {cap} characters in total across stdout and stderr (the end of each is kept, plus a short truncation marker). " +
              $"This call blocks and is killed (with its whole process tree) after timeoutSeconds (default {config.DefaultTimeout}, max {config.MaxTimeout}). " +
              "If a command may take longer than ~30 seconds, use job_start instead, and use job_wait rather than Start-Sleep to wait. Interactive programs that wait for keyboard input are not supported."
            : $"[WSL] Run a bash command inside WSL (Linux) as a login shell, so the environment (PATH, nvm, dotnet, ...) matches an interactive WSL terminal, and wait for it to finish. Use this for Linux paths (/home/..., /mnt/c/...) and any Linux tooling. " +
              "Send the command exactly as you would type it in a terminal: it is delivered to bash untouched, so single/double quotes, $VARS, backticks, heredocs, multi-line scripts and non-ASCII text all work. Never base64-encode a script or wrap it in 'wsl -e bash -lc'. All I/O is UTF-8. " +
              $"Returns stdout, stderr, exitCode, durationMs, timedOut and truncation flags; output is capped at {cap} characters in total across stdout and stderr (the end of each is kept, plus a short truncation marker). " +
              $"This call blocks and is killed (with its whole process tree) after timeoutSeconds (default {config.DefaultTimeout}, max {config.MaxTimeout}). " +
              "If a command may take longer than ~30 seconds, use job_start instead (no setsid/nohup/& needed), and use job_wait rather than sleep to wait. Interactive programs that wait for keyboard input are not supported.";

        Func<string, string?, int?, Dictionary<string, string>?, CancellationToken, Task<CallToolResult>> run =
            (command, workingDirectory, timeoutSeconds, environment, ct) =>
                InstrumentAsync(platform.SyncToolName, command, workingDirectory, null, async () =>
                {
                    var result = await runner.RunAsync(command, workingDirectory, timeoutSeconds, environment, ct);
                    var status = result.Error is not null ? "error" : result.TimedOut ? "timed-out" : "ok";
                    return (Ok(result, ShellBridgeJson.Default.ShellResult, result.Error is not null), result.ExitCode, status, result.Error);
                });

        var options = Options(platform.SyncToolName, description, readOnly: false, destructive: true, openWorld: true);
        return McpServerTool.Create(
            ([Description("The command or script text to run, exactly as you would type it (PowerShell 7 on Windows, bash in WSL).")] string command,
             [Description("Optional working directory, in the native path format of this instance (C:\\... on Windows, /home/... in WSL).")] string? workingDirectory = null,
             [Description("Optional timeout in seconds (see the tool description for the default and maximum).")] int? timeoutSeconds = null,
             [Description("Optional extra environment variables as a name -> value object.")] Dictionary<string, string>? environment = null,
             CancellationToken ct = default) => run(command, workingDirectory, timeoutSeconds, environment, ct),
            options);
    }

    private McpServerTool CreateJobStart() => McpServerTool.Create(
        ([Description("The command or script text to run in the background, exactly as you would type it (PowerShell 7 on Windows, bash in WSL).")] string command,
         [Description("Optional working directory, in the native path format of this instance.")] string? workingDirectory = null,
         [Description("Optional maximum run time in seconds; the job is killed when it is exceeded. Default: unlimited.")] int? maxRuntimeSeconds = null,
         [Description("Optional short label to recognise the job later in job_status.")] string? label = null,
         [Description("Optional extra environment variables as a name -> value object.")] Dictionary<string, string>? environment = null) =>
            Instrument("job_start", command, workingDirectory, null, () =>
            {
                var r = jobs.Start(command, workingDirectory, environment, maxRuntimeSeconds, label);
                return (Ok(r, ShellBridgeJson.Default.JobStartResult), null, "started", null, r.JobId);
            }),
        Options("job_start",
            $"{Env} Start a command in the background and return immediately with a job id. Use this for anything that may run longer than ~30 seconds (builds, test suites, long scripts, overnight runs). " +
            (IsWindows ? "The command is PowerShell 7 text, delivered untouched. " : "The command is bash text run as a login shell, delivered untouched; it is already detached (no setsid/nohup/& needed). ") +
            "stdout and stderr are interleaved into one persistent output log. The job keeps running if this server restarts" + (IsWindows ? "." : " or the WSL session ends.") +
            " Follow up with job_wait (block until it ends or a pattern appears), job_output (read output), job_status (state; no id = list recent jobs) and job_stop. Never sleep-and-poll by hand.",
            readOnly: false, destructive: true, openWorld: true));

    private McpServerTool CreateJobStatus() => McpServerTool.Create(
        ([Description("Job id. Omit to list recent jobs (newest first), which is also how to recover ids after a restart.")] string? id = null) =>
            Instrument("job_status", null, null, id, () =>
            {
                if (string.IsNullOrEmpty(id)) return (Ok(jobs.List(), ShellBridgeJson.Default.JobListResult), null, "ok", null, null);
                var s = jobs.Status(id);
                return (Ok(s, ShellBridgeJson.Default.JobStatusResult), s.ExitCode, s.State, null, s.Id);
            }),
        Options("job_status",
            $"{Env} Get a background job's state (running, exited, killed, timed-out, or lost if its process vanished without an exit code), exit code, start time, elapsed time and output size. " +
            "Without an id, lists recent jobs (id, label, state, start time), newest first; use this to find job ids after a restart. Use job_wait instead of calling this repeatedly.",
            readOnly: true, destructive: false));

    private McpServerTool CreateJobOutput() => McpServerTool.Create(
        ([Description("Job id.")] string id,
         [Description("Return the last N lines. Default 50, max 5000. Ignored when cursor is given.")] int? lines = null,
         [Description("Return everything written since this cursor (from job_start, job_output or job_wait) instead of the last N lines. The response includes the next cursor.")] string? cursor = null,
         [Description("Optional regular expression; only matching lines are returned (like grep).")] string? filter = null) =>
            Instrument("job_output", null, null, id, () =>
            {
                var r = jobs.Output(id, lines, cursor, filter);
                return (Ok(r, ShellBridgeJson.Default.JobOutputResult), r.ExitCode, r.State, null, r.Id);
            }),
        Options("job_output",
            $"{Env} Read a background job's output (stdout and stderr interleaved), size-capped to the last {config.OutputCap} characters in total per response. " +
            "By default returns the last N lines. To read incrementally without re-reading, pass the cursor from the previous response: you then get only what was written since, plus a new cursor. Optional regex filter works like grep.",
            readOnly: true, destructive: false));

    private McpServerTool CreateJobWait() => McpServerTool.Create(
        ([Description("Job id.")] string id,
         [Description("Optional regular expression. The wait ends early as soon as it matches a line of new output.")] string? pattern = null,
         [Description("Maximum seconds to wait (see the tool description for the default and maximum).")] int? timeoutSeconds = null,
         [Description("Cursor from a previous response; only output after it is searched and returned. Omit to start from now.")] string? cursor = null,
         CancellationToken ct = default) =>
            InstrumentAsync("job_wait", null, null, id, async () =>
            {
                var r = await jobs.WaitAsync(id, pattern, timeoutSeconds, cursor, ct);
                return (Ok(r, ShellBridgeJson.Default.JobWaitResult), r.ExitCode, r.State, null);
            }),
        Options("job_wait",
            $"{Env} Block until a background job ends, or a regex appears in its new output, or the wait times out (default {config.WaitDefault} s, max {config.WaitMax} s), whichever comes first. " +
            "Returns the job state and exit code, whether the pattern matched, whether the wait timed out, and the new output since the cursor (size-capped) with a new cursor. " +
            "Use this instead of sleeping. If waitTimedOut is true the job is still running; call job_wait again with the returned cursor.",
            readOnly: true, destructive: false));

    private McpServerTool CreateJobStop() => McpServerTool.Create(
        ([Description("Job id.")] string id) =>
            Instrument("job_stop", null, null, id, () =>
            {
                var r = jobs.Stop(id);
                return (Ok(r, ShellBridgeJson.Default.JobStopResult), r.ExitCode, r.State, null, r.Id);
            }),
        Options("job_stop",
            $"{Env} Stop a background job and its entire process tree, then report its final state. Does nothing if the job already ended.",
            readOnly: false, destructive: true));

    private McpServerToolCreateOptions Options(string name, string description, bool readOnly, bool destructive, bool openWorld = false)
    {
        return new McpServerToolCreateOptions
        {
            Name = name,
            Description = description,
            ReadOnly = readOnly,
            Destructive = destructive,
            OpenWorld = openWorld,
            SerializerOptions = ToolJson.Options,
        };
    }

    private static CallToolResult Ok<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, bool isError = false) =>
        new() { Content = [new TextContentBlock { Text = ShellBridgeJson.Serialize(value, info) }], IsError = isError };

    private static CallToolResult Error(string message) =>
        new() { Content = [new TextContentBlock { Text = message }], IsError = true };

    private CallToolResult Instrument(
        string tool, string? command, string? cwd, string? idArg,
        Func<(CallToolResult Result, int? ExitCode, string Status, string? Error, string? JobId)> body)
    {
        var sw = Stopwatch.StartNew();
        var entry = NewEntry(tool, command, cwd, idArg);
        try
        {
            var (result, exit, status, error, jobId) = body();
            Complete(entry, sw, exit, status, error, jobId);
            return result;
        }
        catch (JobException ex)
        {
            Complete(entry, sw, null, "error", ex.Message, idArg);
            return Error(ex.Message);
        }
        catch (Exception ex)
        {
            Complete(entry, sw, null, "error", ex.Message, idArg);
            return Error($"Unexpected error: {ex.Message}");
        }
    }

    private async Task<CallToolResult> InstrumentAsync(
        string tool, string? command, string? cwd, string? idArg,
        Func<Task<(CallToolResult Result, int? ExitCode, string Status, string? Error)>> body)
    {
        var sw = Stopwatch.StartNew();
        var entry = NewEntry(tool, command, cwd, idArg);
        try
        {
            var (result, exit, status, error) = await body();
            Complete(entry, sw, exit, status, error, idArg);
            return result;
        }
        catch (OperationCanceledException)
        {
            Complete(entry, sw, null, "cancelled", null, idArg);
            throw;
        }
        catch (JobException ex)
        {
            Complete(entry, sw, null, "error", ex.Message, idArg);
            return Error(ex.Message);
        }
        catch (Exception ex)
        {
            Complete(entry, sw, null, "error", ex.Message, idArg);
            return Error($"Unexpected error: {ex.Message}");
        }
    }

    private AuditEntry NewEntry(string tool, string? command, string? cwd, string? jobId) => new()
    {
        Ts = DateTimeOffset.UtcNow.ToString("o"), Tool = tool, Target = platform.Target,
        Command = command, Cwd = cwd, JobId = jobId,
    };

    private void Complete(AuditEntry e, Stopwatch sw, int? exit, string status, string? error, string? jobId)
    {
        e.DurationMs = sw.ElapsedMilliseconds;
        e.ExitCode = exit;
        e.Status = status;
        e.Error = error;
        e.JobId ??= jobId;
        if (jobId is not null) e.JobId = jobId;
        audit.Write(e);
    }
}
