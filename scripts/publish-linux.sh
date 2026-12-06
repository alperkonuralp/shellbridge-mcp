#!/usr/bin/env bash
# Publishes the linux-x64 Native AOT build of ShellBridge (run in WSL/Linux).
# Usage: scripts/publish-linux.sh [output-dir]   (default: artifacts/linux-x64)
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
out="${1:-$root/artifacts/linux-x64}"
dotnet publish "$root/src/ShellBridge.Linux/ShellBridge.Linux.csproj" -r linux-x64 -c Release -o "$out"
echo "Built: $out/shellbridge"
