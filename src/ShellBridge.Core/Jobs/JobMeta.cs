using System.Text.Json.Serialization;

namespace ShellBridge.Jobs;

/// <summary>Persisted in <c>meta.json</c> inside each job directory.</summary>
public sealed class JobMeta
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string? Label { get; set; }
    [JsonPropertyName("target")] public string Target { get; set; } = "";
    [JsonPropertyName("command")] public string Command { get; set; } = "";
    [JsonPropertyName("cwd")] public string? Cwd { get; set; }
    [JsonPropertyName("startedAtUtc")] public DateTimeOffset StartedAtUtc { get; set; }
    [JsonPropertyName("maxRuntimeSeconds")] public int? MaxRuntimeSeconds { get; set; }
    [JsonPropertyName("pid")] public int Pid { get; set; }
    [JsonPropertyName("pidStartTicks")] public long PidStartTicks { get; set; }
    [JsonPropertyName("bootId")] public string? BootId { get; set; }
    [JsonPropertyName("stopRequested")] public bool StopRequested { get; set; }
    [JsonPropertyName("timedOutByServer")] public bool TimedOutByServer { get; set; }
}

public static class JobStates
{
    public const string Running = "running";
    public const string Exited = "exited";
    public const string Killed = "killed";
    public const string TimedOut = "timed-out";
    public const string Lost = "lost";
}

public static class JobFiles
{
    /// <summary>Marker file in a job directory: the job's wrapper killed it for exceeding its max runtime.</summary>
    public const string TimedOutMarker = "timedout";
}
