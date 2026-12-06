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
        SecureFs.CreateDirectory(config.JobsDir);
        while (true)
        {
            var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            var dir = DirOf(id);
            if (Directory.Exists(dir)) continue;
            SecureFs.CreateDirectory(dir);
            SecureFs.WriteAllBytes(OutputPath(id), []);
            return id;
        }
    }

    public void Save(JobMeta meta)
    {
        var path = Path.Combine(DirOf(meta.Id), "meta.json");
        var tmp = path + ".tmp";
        SecureFs.WriteAllText(tmp, JsonSerializer.Serialize(meta, JobMetaJsonContext.Default.JobMeta));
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

    /// <summary>Writes the exit file (atomically) unless one exists already.</summary>
    public void WriteExitIfMissing(string id, int code)
    {
        var path = ExitPath(id);
        if (File.Exists(path)) return;
        var tmp = path + ".tmp";
        SecureFs.WriteAllText(tmp, code.ToString(CultureInfo.InvariantCulture));
        File.Move(tmp, path, overwrite: false);
    }

    private string TrimPath(string id) => Path.Combine(DirOf(id), "out.trimmed");

    /// <summary>Bytes at the start of out.log that were dropped to honour the size cap (cursors stay valid).</summary>
    public long ReadTrimmed(string id)
    {
        try { return long.TryParse(File.ReadAllText(TrimPath(id)).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public void WriteTrimmed(string id, long bytes)
    {
        var tmp = TrimPath(id) + ".tmp";
        SecureFs.WriteAllText(tmp, bytes.ToString(CultureInfo.InvariantCulture));
        File.Move(tmp, TrimPath(id), overwrite: true);
    }

    /// <summary>Jobs that have not written an exit file yet (cheap: no meta parsing for finished jobs).</summary>
    public IEnumerable<JobMeta> ListUnfinished()
    {
        if (!Directory.Exists(config.JobsDir)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(config.JobsDir))
        {
            var id = Path.GetFileName(dir);
            if (File.Exists(ExitPath(id))) continue;
            if (TryLoad(id) is { } meta) yield return meta;
        }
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
