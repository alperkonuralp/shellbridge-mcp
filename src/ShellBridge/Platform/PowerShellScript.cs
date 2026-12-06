using System.Text;

namespace ShellBridge.Platform;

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

    public static void WriteJobWrapper(string path, string pwsh, string jobScript, string exitFile)
    {
        var text = Prologue + "\n" +
            $"& {Quote(pwsh)} -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {Quote(jobScript)}\n" +
            "$sb__rc = $LASTEXITCODE\n" +
            $"[IO.File]::WriteAllText({Quote(exitFile + ".tmp")}, [string]$sb__rc)\n" +
            $"Move-Item -LiteralPath {Quote(exitFile + ".tmp")} -Destination {Quote(exitFile)} -Force\n" +
            "exit $sb__rc\n";
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
