#!/usr/bin/env bash
# Builds the linux-x64 binary and installs it to ~/.local/bin/shellbridge.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
"$root/scripts/publish-linux.sh" "$root/artifacts/linux-x64"
mkdir -p "$HOME/.local/bin"
install -m 755 "$root/artifacts/linux-x64/shellbridge" "$HOME/.local/bin/shellbridge"
"$HOME/.local/bin/shellbridge" --version
