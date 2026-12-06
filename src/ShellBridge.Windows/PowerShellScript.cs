using System.Text;
using ShellBridge.Jobs;

namespace ShellBridge.Windows;


/// <summary>
/// Builds the script file handed to pwsh. The user's text is embedded verbatim: it never travels through
/// a command line. The footer reproduces <c>pwsh -Command</c> exit-code semantics.
/// </summary>
internal static class PowerShellScript
{
    private const string Prologue =
        "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); [Console]::InputEncoding = [Text.UTF8Encoding]::new($false); " +
        "$OutputEncoding = [Text.UTF8Encoding]::new($false); $ProgressPreference = 'SilentlyContinue'; $PSStyle.OutputRendering = 'PlainText'";

    private const string Footer =
        "$sb__ok = $?; $sb__rc = $LASTEXITCODE\n" +
        "if ($sb__ok) { exit 0 } elseif ($null -ne $sb__rc -and $sb__rc -ne 0) { exit $sb__rc } else { exit 1 }\n";

    public static void WriteCommandScript(string path, string command)
    {
        var text = Prologue + "\n" + command + "\n" + Footer;
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Quote(string path) => "'" + path.Replace("'", "''") + "'";

    /// <summary>
    /// The wrapper outlives the server, so it enforces <paramref name="maxRuntimeSeconds"/> itself: on expiry it kills
    /// the job's whole process tree, writes the marker and exits with 124 (as timeout(1) does on WSL). The exit file is
    /// written before the kill so the outcome is always 124 no matter what happens to the wrapper itself; the kill
    /// terminates the named job object, which also reaches grandchildren whose parent already exited.
    /// </summary>
    public static void WriteJobWrapper(string path, string pwsh, string jobScript, string exitFile, string timedOutFile, int? maxRuntimeSeconds, string jobObjectName)
    {
        var limitMs = maxRuntimeSeconds is > 0 ? (long)maxRuntimeSeconds.Value * 1000 : 0;
        var text = Prologue + "\n" +
            $"$sb__psi = [Diagnostics.ProcessStartInfo]::new({Quote(pwsh)})\n" +
            $"foreach ($sb__a in '-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',{Quote(jobScript)}) {{ $sb__psi.ArgumentList.Add($sb__a) }}\n" +
            "$sb__psi.UseShellExecute = $false\n" +
            "$sb__p = [Diagnostics.Process]::Start($sb__psi)\n" +
            $"if ({limitMs} -gt 0 -and -not $sb__p.WaitForExit({limitMs})) {{\n" +
            $"  [IO.File]::WriteAllText({Quote(timedOutFile)}, '1')\n" +
            "  $sb__rc = 124\n" +
            $"  [IO.File]::WriteAllText({Quote(exitFile + ".tmp")}, '124')\n" +
            $"  Move-Item -LiteralPath {Quote(exitFile + ".tmp")} -Destination {Quote(exitFile)} -Force\n" +
            "  try { $sb__p.Kill($true) } catch { }\n" +
            "  try {\n" +
            "    Add-Type -Namespace Sb -Name Jo -MemberDefinition '[System.Runtime.InteropServices.DllImport(\"kernel32.dll\", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] public static extern System.IntPtr OpenJobObject(uint access, bool inherit, string name); [System.Runtime.InteropServices.DllImport(\"kernel32.dll\", SetLastError = true)] public static extern bool TerminateJobObject(System.IntPtr job, uint code);'\n" +
            $"    $sb__j = [Sb.Jo]::OpenJobObject(0x8, $false, {Quote(jobObjectName)})\n" +
            "    if ($sb__j -ne [IntPtr]::Zero) { [void][Sb.Jo]::TerminateJobObject($sb__j, 124) }\n" +
            "  } catch { }\n" +
            "} else {\n" +
            "  $sb__p.WaitForExit()\n" +
            "  $sb__rc = $sb__p.ExitCode\n" +
            "}\n" +
            $"[IO.File]::WriteAllText({Quote(exitFile + ".tmp")}, [string]$sb__rc)\n" +
            $"Move-Item -LiteralPath {Quote(exitFile + ".tmp")} -Destination {Quote(exitFile)} -Force\n" +
            "exit $sb__rc\n";
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
