using System.Text.Json;
using ShellBridge.Config;
using ShellBridge.Core;

namespace ShellBridge.Audit;

public sealed class AuditEntry
{
    public string Ts { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Command { get; set; }
    public string? Cwd { get; set; }
    public string? JobId { get; set; }
    public long DurationMs { get; set; }
    public int? ExitCode { get; set; }
    public string? Status { get; set; }
    public string? Error { get; set; }
}

/// <summary>Append-only JSONL log of tool calls. Records commands, never output.</summary>
public sealed class AuditLog(ShellBridgeConfig config)
{
    private const int KeepFiles = 3;
    private readonly object _lock = new();
    private string LogPath => Path.Combine(config.LogsDir, "audit.jsonl");

    public void Write(AuditEntry entry)
    {
        try
        {
            var line = JsonSerializer.Serialize(entry, ShellBridgeJson.Default.AuditEntry);
            lock (_lock)
            {
                Directory.CreateDirectory(config.LogsDir);
                Rotate();
                var existed = File.Exists(LogPath);
                File.AppendAllText(LogPath, line + "\n");
                if (!existed && !OperatingSystem.IsWindows())
                    File.SetUnixFileMode(LogPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"shellbridge: audit log write failed: {ex.Message}");
        }
    }

    private void Rotate()
    {
        var info = new FileInfo(LogPath);
        if (!info.Exists || info.Length < config.AuditMaxBytes) return;
        for (var i = KeepFiles - 1; i >= 1; i--)
        {
            var src = $"{LogPath}.{i}";
            if (File.Exists(src)) File.Move(src, $"{LogPath}.{i + 1}", overwrite: true);
        }
        File.Move(LogPath, $"{LogPath}.1", overwrite: true);
    }
}
