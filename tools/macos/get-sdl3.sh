#!/bin/bash
# SDL3（窓とキー入力）を公式からダウンロードして、TakeTaikoSimulator/libSDL3.dylib に置く
#   使い方：./tools/macos/get-sdl3.sh            … ダウンロードする
#           ./tools/macos/get-sdl3.sh <dmg>      … もうある dmg を使う
#   中身が公式と同じかを SHA-256 で確かめる。Git には入れない（.gitignore）。ライセンスは zlib（THIRD-PARTY-NOTICES.txt）
set -euo pipefail
VERSION=3.4.22
SHA=9f5e89a9280b25ed82fc74f647d56fc75e5aac10da3e79851db43c9725365231
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
WORK="$(mktemp -d)"
MOUNT="$WORK/mount"
trap 'hdiutil detach "$MOUNT" -quiet 2>/dev/null || true; rm -rf "$WORK"' EXIT
DMG="${1:-}"
if [ -z "$DMG" ]; then
  DMG="$WORK/SDL3.dmg"
  curl -fL --max-time 300 -o "$DMG" "https://github.com/libsdl-org/SDL/releases/download/release-$VERSION/SDL3-$VERSION.dmg"
fi
echo "$SHA  $DMG" | shasum -a 256 -c - || { echo "公式のファイルと違います。止めました"; exit 1; }
mkdir "$MOUNT"
hdiutil attach "$DMG" -mountpoint "$MOUNT" -nobrowse -readonly -quiet
cp "$MOUNT/SDL3.xcframework/macos-arm64_x86_64/SDL3.framework/Versions/A/SDL3" "$ROOT/TakeTaikoSimulator/libSDL3.dylib"
echo "✅ TakeTaikoSimulator/libSDL3.dylib（SDL ${VERSION}）を置きました"
