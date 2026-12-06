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
    // Same metadata as Default, but non-ASCII text and quotes are written as-is (UTF-8) instead of \uXXXX escapes.
    private static readonly Lazy<JsonSerializerOptions> Relaxed = new(() => new(Default!.Options)
    {
        Encoder = new Utf8JsonEncoder(),
    });

    public static string Serialize<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.Serialize(value, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)Relaxed.Value.GetTypeInfo(typeof(T))!);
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

/// <summary>
/// Escapes only what JSON requires (quotes, backslash, control characters) plus U+2028/2029. Unlike
/// <see cref="System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/> it also leaves characters outside the
/// BMP (emoji) as-is. Safe here: the output is a JSON text block, never embedded in HTML.
/// </summary>
internal sealed unsafe class Utf8JsonEncoder : System.Text.Encodings.Web.JavaScriptEncoder
{
    private static readonly System.Text.Encodings.Web.JavaScriptEncoder Inner =
        System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    public override int MaxOutputCharactersPerInputCharacter => Inner.MaxOutputCharactersPerInputCharacter;

    public override bool WillEncode(int unicodeScalar) =>
        unicodeScalar < 0x20 || unicodeScalar is '"' or '\\' or 0x7F or 0x2028 or 0x2029 || (unicodeScalar is >= 0x80 and <= 0x9F);

    public override int FindFirstCharacterToEncode(char* text, int textLength)
    {
        for (var i = 0; i < textLength; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < textLength && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c) || WillEncode(c)) return i;
        }
        return -1;
    }

    public override bool TryEncodeUnicodeScalar(int unicodeScalar, char* buffer, int bufferLength, out int numberOfCharactersWritten) =>
        Inner.TryEncodeUnicodeScalar(unicodeScalar, buffer, bufferLength, out numberOfCharactersWritten);
}
