namespace ShellBridge.Config;

/// <summary>
/// State holds commands and their output, which can contain secrets. On Linux everything is created private from the
/// start (directories 0700, files 0600), never created loose and tightened afterwards. Windows relies on the ACLs of
/// %LOCALAPPDATA%.
/// </summary>
public static class SecureFs
{
    public const UnixFileMode PrivateDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(path); return; }
        if (Directory.Exists(path)) return;
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) CreateDirectory(parent);
        Directory.CreateDirectory(path, PrivateDir);
    }

    /// <summary>Creates the state directories private and tightens ones left over from older versions.</summary>
    public static void EnsureStateDirs(ShellBridgeConfig config)
    {
        foreach (var dir in new[] { config.StateDir, config.JobsDir, config.LogsDir })
        {
            try
            {
                CreateDirectory(dir);
                if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(dir) != PrivateDir) File.SetUnixFileMode(dir, PrivateDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"shellbridge: cannot prepare '{dir}': {ex.Message}");
            }
        }
    }

    /// <summary>Opens a file for writing, created 0600 on Linux if it does not exist yet.</summary>
    public static FileStream OpenWrite(string path, FileMode mode, FileShare share = FileShare.Read)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = share };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        return new FileStream(path, options);
    }

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        using var fs = OpenWrite(path, FileMode.Create);
        fs.Write(bytes);
    }

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, new System.Text.UTF8Encoding(false).GetBytes(text));
}
