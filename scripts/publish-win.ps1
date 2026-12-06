#Requires -Version 7
<#
.SYNOPSIS  Publishes the win-x64 Native AOT build of ShellBridge (run on Windows).
.PARAMETER Output  Output directory (default: artifacts/win-x64).
#>
param([string]$Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'win-x64'))
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot '..' 'src' 'ShellBridge.Windows' 'ShellBridge.Windows.csproj'

# The ILCompiler targets run the MSVC environment setup (vcvars) in cmd, which appends to PATH. cmd rejects lines longer
# than 8,191 characters ("The input line is too long"), so a long caller PATH breaks the link step. Publish with a
# deduplicated PATH of existing directories and, if that is still long, a minimal one.
$originalPath = $env:PATH
try {
    $maxPathLength = 2000
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $kept = foreach ($dir in $originalPath -split ';') {
        $d = $dir.Trim().Trim('"')
        if ($d -and (Test-Path -LiteralPath $d -PathType Container) -and $seen.Add($d)) { $d }
    }
    $shortPath = $kept -join ';'
    if ($shortPath.Length -gt $maxPathLength) {
        $dotnetDir = Split-Path -Parent (Get-Command dotnet).Source
        $sys = [Environment]::GetFolderPath('System')
        $shortPath = @($dotnetDir, $sys, (Split-Path -Parent $sys), (Join-Path $sys 'Wbem'), (Join-Path $sys 'WindowsPowerShell\v1.0')) -join ';'
        Write-Host "PATH is $($originalPath.Length) characters; publishing with a minimal PATH ($($shortPath.Length) characters)."
    }
    $env:PATH = $shortPath
    dotnet publish $proj -r win-x64 -c Release -o $Output
    $publishExit = $LASTEXITCODE
}
finally { $env:PATH = $originalPath }
if ($publishExit -ne 0) { throw "publish failed ($publishExit)" }
Write-Host "Built: $(Join-Path $Output 'shellbridge.exe')"
