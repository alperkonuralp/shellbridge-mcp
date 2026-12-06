#Requires -Version 7
<#
.SYNOPSIS  Publishes the win-x64 Native AOT build of ShellBridge (run on Windows).
.PARAMETER Output  Output directory (default: artifacts/win-x64).
#>
param([string]$Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'win-x64'))
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot '..' 'src' 'ShellBridge' 'ShellBridge.csproj'
dotnet publish $proj -r win-x64 -c Release -o $Output
if ($LASTEXITCODE -ne 0) { throw "publish failed ($LASTEXITCODE)" }
Write-Host "Built: $(Join-Path $Output 'shellbridge.exe')"
