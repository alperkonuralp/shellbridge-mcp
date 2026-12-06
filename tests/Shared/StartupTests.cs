using System.Diagnostics;

namespace ShellBridge.Tests;

/// <summary>
/// Startup must not read or watch the working directory: Claude Desktop launches the server in C:\Windows\System32
/// (or any large tree), and the default .NET host would walk it and set up inotify watches.
/// </summary>
public class StartupTests
{
    private static string Exe => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "shellbridge.exe" : "shellbridge");

    [Fact]
    public async Task ToolsListIsFastFromALargeWorkingDirectory()
    {
        using var t = new TempState();
        var tree = Path.Combine(t.Dir, "tree");
        for (var a = 0; a < 40; a++)
            for (var b = 0; b < 40; b++)
            {
                var d = Path.Combine(tree, $"a{a}", $"b{b}");
                Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, "f.txt"), "x");
            }

        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = tree,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["SHELLBRIDGE_STATE_DIR"] = Path.Combine(t.Dir, "state");

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        try
        {
            await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""");
            await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            await p.StandardInput.FlushAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string? line = null;
            while (true)
            {
                line = await p.StandardOutput.ReadLineAsync(cts.Token);
                if (line is null || line.Contains("\"id\":2")) break;
            }

            Assert.NotNull(line);
            Assert.Contains("job_start", line);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"tools/list took {sw.Elapsed.TotalSeconds:F1}s");

            if (OperatingSystem.IsLinux())
            {
                var inotify = Directory.EnumerateFileSystemEntries($"/proc/{p.Id}/fd")
                    .Select(f => { try { return new FileInfo(f).LinkTarget; } catch { return null; } })
                    .Count(target => target?.Contains("inotify") == true);
                Assert.Equal(0, inotify);
            }
        }
        finally
        {
            try { p.StandardInput.Close(); } catch { }
            if (!p.WaitForExit(3000)) p.Kill(true);
        }
    }
}
