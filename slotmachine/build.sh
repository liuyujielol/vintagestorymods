#!/usr/bin/env bash
#
# Builds the Slot Machine mod and packs the distributable zip.
#
#   ./build.sh                       # auto-detects ../vintagestory or /opt/vintagestory
#   ./build.sh /path/to/vintagestory  # or pass the game folder
#   VINTAGESTORY_DIR=/path ./build.sh
#
set -euo pipefail
cd "$(dirname "$0")"

GAME_DIR="${VINTAGESTORY_DIR:-}"
if [ $# -gt 0 ] && [ "${1#-}" = "$1" ]; then
  GAME_DIR="$1"
  shift
fi
if [ -z "$GAME_DIR" ]; then
  for candidate in "$(cd .. && pwd)/vintagestory" "/opt/vintagestory" "/opt/vintagestory-server" "/opt/vintagestory-server-1.22.8"; do
    if [ -f "$candidate/VintagestoryAPI.dll" ]; then
      GAME_DIR="$candidate"
      break
    fi
  done
fi
if [ ! -f "$GAME_DIR/VintagestoryAPI.dll" ]; then
  echo "error: VintagestoryAPI.dll not found in GAME_DIR=$GAME_DIR" >&2
  echo "       pass the Vintage Story 1.22.8 (client or server) folder as the first argument" >&2
  exit 1
fi

VERSION="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' modinfo.json | head -n 1)"
if [ -z "$VERSION" ]; then
  echo "error: could not read version from modinfo.json" >&2
  exit 1
fi

dotnet build -c Release -p:VintagestoryDir="$GAME_DIR" "$@"

ZIP="dist/slotmachine-${VERSION}.zip"
rm -f "$ZIP"
( cd dist/slotmachine && zip -qr "../slotmachine-${VERSION}.zip" modinfo.json worldconfig.json SlotMachine.dll assets )

echo "built:"
echo "  dist/slotmachine/            (unpacked mod folder, put this in Mods/)"
echo "  $ZIP   (zip root contains modinfo.json and worldconfig.json)"
