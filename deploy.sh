#!/usr/bin/env bash
# Build the mod and copy SeamlessOutdoors.dll into the game's Mods folder (the csproj does the copy).
# Usage: ./deploy.sh [game path]
set -euo pipefail
GAME="${1:-${TLD_PATH:-/mnt/d/Games/steamapps/common/TheLongDark}}"
cd "$(dirname "$0")"
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1
[ -d "$GAME/MelonLoader" ] || { echo "Game not found: $GAME" >&2; exit 1; }
dotnet build SeamlessOutdoors.csproj -c Release -nologo -v q -p:TheLongDarkPath="$GAME" -o /tmp/so-out
cp -f /tmp/so-out/SeamlessOutdoors.dll "$GAME/Mods/"
echo "Deployed: $GAME/Mods/SeamlessOutdoors.dll ($(date +%T))"
