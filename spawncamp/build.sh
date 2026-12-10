#!/usr/bin/env bash
#
# Builds the mod and packs the distributable zip.
#
#   ./build.sh                 # build + pack
#   ./build.sh -p:VintagestoryDir=/path/to/vintagestory
#
set -euo pipefail
cd "$(dirname "$0")"

dotnet build -c Release "$@"

rm -f dist/spawncamp-1.1.2.zip
(
  cd dist/spawncamp
  zip -qr ../spawncamp-1.1.2.zip modinfo.json SpawnCamp.dll assets
)

echo "built:"
echo "  dist/spawncamp/            (unpacked mod folder)"
echo "  dist/spawncamp-1.1.2.zip   (zip root contains modinfo.json)"
