using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShellBridge.Config;

namespace ShellBridge.Jobs;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(JobMeta))]
internal sealed partial class JobMetaJsonContext : JsonSerializerContext;

/// <summary>Disk layout: jobs/&lt;id&gt;/{meta.json,out.log,exit,...}. All state lives here so it survives restarts.</summary>
public sealed class JobStore(ShellBridgeConfig config)
{
    public static bool IsValidId(string? id) =>
        id is { Length: 8 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public string DirOf(string id) => Path.Combine(config.JobsDir, id);
    public string OutputPath(string id) => Path.Combine(DirOf(id), "out.log");
    public string ExitPath(string id) => Path.Combine(DirOf(id), "exit");

    public string CreateJobDir()
    {
        Directory.CreateDirectory(config.JobsDir);
        while (true)
        {
            var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            var dir = DirOf(id);
            if (Directory.Exists(dir)) continue;
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllBytes(OutputPath(id), []);
            return id;
        }
    }

    public void Save(JobMeta meta)
    {
        var path = Path.Combine(DirOf(meta.Id), "meta.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(meta, JobMetaJsonContext.Default.JobMeta));
        File.Move(tmp, path, overwrite: true);
    }

    public JobMeta? TryLoad(string id)
    {
        if (!IsValidId(id)) return null;
        try
        {
            var text = File.ReadAllText(Path.Combine(DirOf(id), "meta.json"));
            return JsonSerializer.Deserialize(text, JobMetaJsonContext.Default.JobMeta);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public IEnumerable<JobMeta> ListAll()
    {
        if (!Directory.Exists(config.JobsDir)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(config.JobsDir))
            if (TryLoad(Path.GetFileName(dir)) is { } meta) yield return meta;
    }

    /// <summary>The recorded exit code, or null while the exit file does not exist.</summary>
    public (int Code, DateTimeOffset EndedUtc)? ReadExit(string id)
    {
        try
        {
            var path = ExitPath(id);
            var text = File.ReadAllText(path).Trim();
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) return null;
            return (code, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public long OutputLength(string id)
    {
        try { return new FileInfo(OutputPath(id)).Length; }
        catch (IOException) { return 0; }
    }

    public void Delete(string id)
    {
        try { Directory.Delete(DirOf(id), recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
