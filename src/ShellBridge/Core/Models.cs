using System.Text.Json;
using System.Text.Json.Serialization;
using ShellBridge.Audit;

namespace ShellBridge.Core;

public sealed record ShellResult(
    string Stdout, string Stderr, int? ExitCode, bool TimedOut, long DurationMs,
    bool StdoutTruncated, bool StderrTruncated, long StdoutTotalChars, long StderrTotalChars, string? Error = null);

public sealed record JobStartResult(string JobId, string State, string Target, string StartedAtUtc, string Cursor, string? Label);

public sealed record JobSummary(string Id, string? Label, string Target, string State, string StartedAtUtc);

public sealed record JobListResult(IReadOnlyList<JobSummary> Jobs);

public sealed record JobStatusResult(
    string Id, string? Label, string Target, string State, int? ExitCode, string StartedAtUtc,
    double ElapsedSeconds, long OutputBytes, string Command, string? WorkingDirectory, int? MaxRuntimeSeconds);

public sealed record JobOutputResult(
    string Id, string State, int? ExitCode, string Output, string Cursor, bool Truncated, long OutputBytes);

public sealed record JobWaitResult(
    string Id, string State, int? ExitCode, bool Matched, bool WaitTimedOut, double WaitedSeconds,
    string Output, string Cursor, bool Truncated, long OutputBytes);

public sealed record JobStopResult(string Id, string State, int? ExitCode);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false,
    UseStringEnumConverter = false)]
[JsonSerializable(typeof(ShellResult))]
[JsonSerializable(typeof(JobStartResult))]
[JsonSerializable(typeof(JobListResult))]
[JsonSerializable(typeof(JobStatusResult))]
[JsonSerializable(typeof(JobOutputResult))]
[JsonSerializable(typeof(JobWaitResult))]
[JsonSerializable(typeof(JobStopResult))]
[JsonSerializable(typeof(AuditEntry))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
public sealed partial class ShellBridgeJson : JsonSerializerContext
{
    public static string Serialize<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.Serialize(value, info);
}

public static class ToolJson
{
    /// <summary>Options for tool schemas: the SDK's own protocol types plus ours.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(ModelContextProtocol.McpJsonUtilities.DefaultOptions);
        options.TypeInfoResolverChain.Add(ShellBridgeJson.Default);
        return options;
    }
}
