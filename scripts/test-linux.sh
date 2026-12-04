#!/usr/bin/env bash
# Builds and tests the cross-platform projects on Linux (WSL or CI), per spec §5.3.
# Usage (from Windows): wsl -d Ubuntu-26.04 -- bash scripts/test-linux.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

# Keep Linux build output separate from the Windows obj/bin folders in the
# shared working tree, so neither side invalidates the other's restore.
ARTIFACTS="$ROOT/artifacts/linux"

PROJECTS=(
  tests/MusicBurner.Core.Tests
  tests/MusicBurner.Optical.Tests
  tests/MusicBurner.Audio.Tests
  tests/MusicBurner.Tags.Tests
)

for project in "${PROJECTS[@]}"; do
  echo "==> dotnet test $project"
  dotnet test "$project" --artifacts-path "$ARTIFACTS" "$@"
done
