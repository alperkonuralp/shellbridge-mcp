using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShellBridge.Config;

/// <summary>
/// Effective settings. Precedence: environment variables, then config.json, then defaults.
/// </summary>
public sealed class ShellBridgeConfig
{
    public const int DefaultOutputCap = 30_000;
    public const int DefaultTimeoutSeconds = 60;
    public const int DefaultMaxTimeoutSeconds = 600;
    public const int DefaultWaitSeconds = 120;
    public const int DefaultWaitMaxSeconds = 300;
    public const int DefaultRetentionDays = 7;
    public const long DefaultAuditMaxBytes = 5 * 1024 * 1024;
    public const int DefaultMaxJobOutputBytes = 50 * 1024 * 1024;

    public string StateDir { get; init; } = DefaultStateDir(Environment.GetEnvironmentVariable);
    public int OutputCap { get; init; } = DefaultOutputCap;
    public int DefaultTimeout { get; init; } = DefaultTimeoutSeconds;
    public int MaxTimeout { get; init; } = DefaultMaxTimeoutSeconds;
    public int WaitDefault { get; init; } = DefaultWaitSeconds;
    public int WaitMax { get; init; } = DefaultWaitMaxSeconds;
    public int RetentionDays { get; init; } = DefaultRetentionDays;
    public long AuditMaxBytes { get; init; } = DefaultAuditMaxBytes;
    /// <summary>Per-job log cap in bytes; beyond it the oldest output is dropped and the tail kept.</summary>
    public int MaxJobOutputBytes { get; init; } = DefaultMaxJobOutputBytes;
    public string? PwshPath { get; init; }
    public IReadOnlySet<string> DisabledTools { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public string JobsDir => Path.Combine(StateDir, "jobs");
    public string LogsDir => Path.Combine(StateDir, "logs");
    public string TempDir => Path.Combine(StateDir, "tmp");

    public bool IsToolEnabled(string tool) => !DisabledTools.Contains(tool);

    public static string DefaultStateDir(Func<string, string?> env)
    {
        if (OperatingSystem.IsWindows())
        {
            var local = env("LOCALAPPDATA");
            if (string.IsNullOrEmpty(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "ShellBridge");
        }

        var xdg = env("XDG_STATE_HOME");
        if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, "shellbridge");
        var home = env("HOME");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "state", "shellbridge");
    }

    public static ShellBridgeConfig Load() => Load(Environment.GetEnvironmentVariable, Console.Error.WriteLine);

    public static ShellBridgeConfig Load(Func<string, string?> env, Action<string> warn)
    {
        var defaultDir = DefaultStateDir(env);
        var configPath = env("SHELLBRIDGE_CONFIG");
        if (string.IsNullOrWhiteSpace(configPath)) configPath = Path.Combine(defaultDir, "config.json");

        ConfigFile file = new();
        if (File.Exists(configPath))
        {
            try
            {
                file = JsonSerializer.Deserialize(File.ReadAllText(configPath), ConfigJsonContext.Default.ConfigFile) ?? new();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                warn($"shellbridge: ignoring unreadable config '{configPath}': {ex.Message}");
            }
        }

        var disabled = new HashSet<string>(file.DisabledTools ?? [], StringComparer.OrdinalIgnoreCase);
        var disabledEnv = env("SHELLBRIDGE_DISABLED_TOOLS");
        if (disabledEnv is not null)
        {
            disabled = new HashSet<string>(
                disabledEnv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);
        }

        int maxTimeout = Positive(env("SHELLBRIDGE_MAX_TIMEOUT_SECONDS"), file.MaxTimeoutSeconds, DefaultMaxTimeoutSeconds);
        int waitMax = Positive(env("SHELLBRIDGE_WAIT_MAX_SECONDS"), file.WaitMaxSeconds, DefaultWaitMaxSeconds);
        return new ShellBridgeConfig
        {
            StateDir = FirstNonEmpty(env("SHELLBRIDGE_STATE_DIR"), file.StateDir) ?? defaultDir,
            OutputCap = Positive(env("SHELLBRIDGE_OUTPUT_CAP"), file.OutputCap, DefaultOutputCap),
            MaxTimeout = maxTimeout,
            DefaultTimeout = Math.Min(Positive(env("SHELLBRIDGE_DEFAULT_TIMEOUT_SECONDS"), file.DefaultTimeoutSeconds, DefaultTimeoutSeconds), maxTimeout),
            WaitMax = waitMax,
            WaitDefault = Math.Min(Positive(env("SHELLBRIDGE_WAIT_DEFAULT_SECONDS"), file.WaitDefaultSeconds, DefaultWaitSeconds), waitMax),
            RetentionDays = Positive(env("SHELLBRIDGE_RETENTION_DAYS"), file.RetentionDays, DefaultRetentionDays),
            AuditMaxBytes = Positive(env("SHELLBRIDGE_AUDIT_MAX_BYTES"), (int?)file.AuditMaxBytes, (int)DefaultAuditMaxBytes),
            MaxJobOutputBytes = Positive(env("SHELLBRIDGE_MAX_JOB_OUTPUT_BYTES"), file.MaxJobOutputBytes, DefaultMaxJobOutputBytes),
            PwshPath = FirstNonEmpty(env("SHELLBRIDGE_PWSH_PATH"), file.PwshPath),
            DisabledTools = disabled,
        };
    }

    private static string? FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a : !string.IsNullOrWhiteSpace(b) ? b : null;

    private static int Positive(string? envValue, int? fileValue, int fallback)
    {
        if (int.TryParse(envValue, out var e) && e > 0) return e;
        if (fileValue is > 0) return fileValue.Value;
        return fallback;
    }
}

public sealed class ConfigFile
{
    [JsonPropertyName("stateDir")] public string? StateDir { get; set; }
    [JsonPropertyName("outputCap")] public int? OutputCap { get; set; }
    [JsonPropertyName("defaultTimeoutSeconds")] public int? DefaultTimeoutSeconds { get; set; }
    [JsonPropertyName("maxTimeoutSeconds")] public int? MaxTimeoutSeconds { get; set; }
    [JsonPropertyName("waitDefaultSeconds")] public int? WaitDefaultSeconds { get; set; }
    [JsonPropertyName("waitMaxSeconds")] public int? WaitMaxSeconds { get; set; }
    [JsonPropertyName("retentionDays")] public int? RetentionDays { get; set; }
    [JsonPropertyName("auditMaxBytes")] public long? AuditMaxBytes { get; set; }
    [JsonPropertyName("maxJobOutputBytes")] public int? MaxJobOutputBytes { get; set; }
    [JsonPropertyName("pwshPath")] public string? PwshPath { get; set; }
    [JsonPropertyName("disabledTools")] public string[]? DisabledTools { get; set; }
}

[JsonSourceGenerationOptions(ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(ConfigFile))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;
