#!/usr/bin/env bash
# Cloud startup script: installs ICU and the .NET 11 SDK (preview channel).
set -euo pipefail

DOTNET_CHANNEL="11.0"
DOTNET_QUALITY="ga"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"

SUDO=""
if [ "$(id -u)" -ne 0 ]; then SUDO="sudo"; fi

# --- ICU (+ dotnet-install prerequisites) ---
if command -v apt-get >/dev/null 2>&1; then
  $SUDO apt-get update -y
  $SUDO apt-get install -y --no-install-recommends ca-certificates curl libicu-dev tzdata
elif command -v dnf >/dev/null 2>&1; then
  $SUDO dnf install -y ca-certificates curl libicu tzdata
elif command -v apk >/dev/null 2>&1; then
  $SUDO apk add --no-cache ca-certificates curl icu-libs icu-data-full tzdata bash
fi

# --- .NET 11 SDK ---
if ! "$DOTNET_ROOT/dotnet" --list-sdks 2>/dev/null | grep -q '^11\.'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel "$DOTNET_CHANNEL" --quality "$DOTNET_QUALITY" --install-dir "$DOTNET_ROOT"
fi

# Persist environment for later shells.
PROFILE_LINE='export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"; export DOTNET_CLI_TELEMETRY_OPTOUT=1; export DOTNET_NOLOGO=1'
grep -qF 'DOTNET_ROOT="$HOME/.dotnet"' "$HOME/.bashrc" 2>/dev/null || echo "$PROFILE_LINE" >> "$HOME/.bashrc"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"

dotnet --info
