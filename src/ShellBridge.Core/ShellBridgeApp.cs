using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using ShellBridge.Audit;
using ShellBridge.Config;
using ShellBridge.Core;
using ShellBridge.Jobs;
using ShellBridge.Platform;
using ShellBridge.Tools;

namespace ShellBridge;

/// <summary>The shared server: flags, wiring and the stdio MCP host. Each OS entry point supplies its own platform.</summary>
public static class ShellBridgeApp
{
    public const string Version = "1.0.0";

    public static async Task<int> RunAsync(string[] args, Func<ShellBridgeConfig, ShellPlatform> createPlatform)
    {
        var config = ShellBridgeConfig.Load();
        var platform = createPlatform(config);

        if (args.Contains("--version")) { Console.WriteLine($"shellbridge {Version} ({platform.Target})"); return 0; }
        if (args.Contains("--list-tools"))
        {
            foreach (var t in ToolFactory.AllToolNames(platform)) Console.WriteLine($"{t}{(config.IsToolEnabled(t) ? "" : " (disabled)")}");
            return 0;
        }
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine($"""
                ShellBridge MCP {Version} ({platform.Target} instance)
                A local stdio MCP server. Register it in your MCP client; do not run it interactively.

                  --version      print the version and the instance (windows | wsl)
                  --list-tools   print the tools this instance exposes
                  --help         this text

                Configuration: environment variables SHELLBRIDGE_* and {Path.Combine(config.StateDir, "config.json")}
                State directory: {config.StateDir}
                """);
            return 0;
        }

        SecureFs.EnsureStateDirs(config);
        var store = new JobStore(config);
        var jobs = new JobManager(config, platform, store);
        try { jobs.EnforceAllDeadlines(); } catch (Exception ex) { Console.Error.WriteLine($"shellbridge: startup deadline check failed: {ex.Message}"); }
        var audit = new AuditLog(config);
        var runner = new CommandRunner(platform, config);
        var tools = new ToolFactory(config, platform, runner, jobs, audit).Create();

        // The default host builder uses the working directory as content root and watches it for appsettings changes
        // (recursive inotify). Claude Desktop starts us in C:\Windows\System32 (or any big tree), so startup would depend
        // on the cwd. We use none of that: no defaults, content root pinned to the application directory, no file watching.
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            Args = null,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Services.AddLogging();
        builder.Logging.ClearProviders(); // stdout belongs to the MCP protocol
        if (Enum.TryParse<LogLevel>(Environment.GetEnvironmentVariable("SHELLBRIDGE_LOG_LEVEL"), true, out var logLevel) && logLevel != LogLevel.None)
        {
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            builder.Logging.SetMinimumLevel(logLevel);
        }
        builder.Services.AddSingleton(jobs);
        builder.Services.AddHostedService<JobJanitor>();
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "shellbridge", Version = Version };
                o.ServerInstructions = platform.Target == "windows"
                    ? "ShellBridge (Windows instance): run PowerShell 7 on the Windows host with pwsh. Use job_* for anything longer than ~30 s and job_wait instead of sleeping. For WSL/Linux work use the WSL ShellBridge server."
                    : "ShellBridge (WSL instance): run bash inside WSL with wsl_bash. Use job_* for anything longer than ~30 s and job_wait instead of sleeping. Never base64-wrap commands.";
            })
            .WithStdioServerTransport()
            .WithTools(tools);

        await builder.Build().RunAsync();
        return 0;
    }
}
