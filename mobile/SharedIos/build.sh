#!/usr/bin/env bash
# iPhone・iPad のアプリを作って、つないだ機械に入れる共通部分。mobile/GameIos/build.sh・mobile/ProbeIos/build.sh から呼ぶ
#   build.sh <csproj> [install|unsigned|ipa]   … install：つないだ iPhone・iPad に入れる／unsigned：署名なしで、作れるかだけ確かめる／ipa：署名なしの .ipa を work/ に作る（友達が AltStore などで、自分の Apple ID の署名をつけて入れる）
set -euo pipefail
PROJECT="$1"; WHAT="${2:-}"; HERE="$(cd "$(dirname "$PROJECT")" && pwd)"; SHARED="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$SHARED/../.." && pwd)"
XCODE="${XCODE:-/Applications/Xcode.app}"
[ -d "$XCODE/Contents/Developer" ] || { echo "$XCODE がありません。Xcode 26.6 を「アプリケーション」に入れてください（mobile/ProbeIos/README.md の 1）"; exit 1; }
export DEVELOPER_DIR="$XCODE/Contents/Developer"
VERSION="$(xcodebuild -version | sed -n 1p)"   # head だと途中で閉じて、ここで黙って終わることがある; echo "$VERSION"
case "$VERSION" in "Xcode 26.6"*) ;; *) echo "注意：この手順は Xcode 26.6 用です。ほかの版だと .NET が止まることがあります" ;; esac
xcrun --sdk iphoneos --show-sdk-path >/dev/null || { echo "iOS の部品がありません。Xcode を開いて iOS を入れてください"; exit 1; }

# .NET は、本体用を変えないように専用のコピー（work は git に入らない）。最新の ios だと Xcode 27 用になるので、版を決めて入れる
export DOTNET_ROOT="$ROOT/work/dotnet-ios" DOTNET_CLI_TELEMETRY_OPTOUT=1
[ -d "$DOTNET_ROOT" ] || { mkdir -p "$ROOT/work"; SOURCE="$HOME/.dotnet"; [ -d /usr/local/share/dotnet/sdk ] && SOURCE=/usr/local/share/dotnet; cp -cR "$SOURCE" "$DOTNET_ROOT"; }
if ! "$DOTNET_ROOT/dotnet" workload list | grep '^ios .*26\.5\.10318' >/dev/null; then
  "$DOTNET_ROOT/dotnet" workload install ios --from-rollback-file "$SHARED/workload-xcode26.6.json"
fi

LIB="$ROOT/mobile/native/libs/ios/raylib.framework/raylib"
[ -f "$LIB" ] && [ "$LIB" -nt "$ROOT/mobile/native/take_ios.m" ] || "$ROOT/mobile/native/build-native-ios.sh"
SIGN=(); [[ "$WHAT" = unsigned || "$WHAT" = ipa ]] && SIGN=(-p:EnableCodeSigning=false)
# PathMap：作った人のフォルダ名（ユーザー名）を、配るファイルに残さない
"$DOTNET_ROOT/dotnet" build "$PROJECT" -c Release -p:RuntimeIdentifier=ios-arm64 "-p:PathMap=$ROOT=/src" -p:DebugType=none ${SIGN[@]+"${SIGN[@]}"}
APP="$(find "$HERE/bin/Release" -maxdepth 4 -path '*ios-arm64*' -name '*.app' -type d | sed -n 1p)"
[ -n "$APP" ] || { echo "アプリが見つかりません"; exit 1; }
echo "✅ できました：$APP"
if [ "$WHAT" = ipa ]; then
  # .ipa は「Payload/アプリ名.app」を入れた zip
  PACK="$(mktemp -d)"; trap 'rm -rf "$PACK"' EXIT
  IPA="$ROOT/work/$(basename "$APP" .app).ipa"
  mkdir "$PACK/Payload"; cp -cR "$APP" "$PACK/Payload/"; rm -f "$IPA"
  # PathMap が効かない所（.NET の部品の中の、作った場所の記録）も、同じ長さの x に置きかえる。署名の前なので変えてよい
  python3 -I - "$PACK/Payload" "$HOME" <<'PY'
import os, sys
old = sys.argv[2].encode(); new = b"/" + b"x" * (len(old) - 1)
for folder, _, names in os.walk(sys.argv[1]):
    for name in names:
        path = os.path.join(folder, name)
        if os.path.islink(path): continue
        data = open(path, "rb").read()
        if old in data: open(path, "wb").write(data.replace(old, new)); print("作った場所の記録を消した：" + name)
PY
  (cd "$PACK" && zip -qry "$IPA" Payload)
  echo "✅ IPA：$IPA（$(du -h "$IPA" | cut -f1)）"
fi
[ "$WHAT" = install ] || exit 0

LIST="$(mktemp)"; trap 'rm -f "$LIST"' EXIT
xcrun devicectl list devices --json-output "$LIST" >/dev/null
DEVICE="$(python3 -I -c 'import json,sys
for d in json.load(open(sys.argv[1]))["result"]["devices"]:
    if d.get("connectionProperties",{}).get("pairingState")=="paired": print(d["identifier"]); break' "$LIST")"
[ -n "$DEVICE" ] || { echo "iPhone・iPad が見つかりません。ケーブルでつないで「信頼」を押してください"; exit 1; }
xcrun devicectl device install app --device "$DEVICE" "$APP"
echo "✅ 入れました"
