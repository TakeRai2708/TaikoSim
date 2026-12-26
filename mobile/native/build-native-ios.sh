#!/usr/bin/env bash
# iPad・iPhone 用の raylib.framework を作って、BASS と一緒に mobile/native/libs/ios/ に置く（libs は git に入れない）
#   使うもの：Mac と Xcode（iOS の SDK）。raylib は PC 版・Android 版と同じ 6.0、描画は OpenGL ES 3.0
#   使い方：./build-native-ios.sh          … 実機（arm64）
#           ./build-native-ios.sh sim      … シミュレーター（この Mac の CPU に合わせる）。libs/ios-sim/ に置く
#           ./build-native-ios.sh check    … Xcode が無い Mac で、文法と名前だけ確かめる（Mac の UIKit と、TAKE_CHECK_HEADERS に置いた OpenGL ES の公式ヘッダー・EAGL の宣言を使う。動くものは作らない）
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
MODE="${1:-device}"
WORK="$HERE/.work/ios"; LIBS="$HERE/libs/ios"
TARGET=arm64-apple-ios16.0; SDKNAME=iphoneos
if [ "$MODE" = sim ]; then TARGET="$(uname -m)-apple-ios16.0-simulator"; SDKNAME=iphonesimulator; LIBS="$HERE/libs/ios-sim"; fi
OBJ="$WORK/obj-$MODE"
mkdir -p "$OBJ" "$LIBS"
[ -d "$WORK/raylib" ] || git -c advice.detachedHead=false clone -q --depth 1 --branch 6.0 https://github.com/raysan5/raylib.git "$WORK/raylib"
SRC="$WORK/raylib/src"

# raylib を少し変える（iOS だけ。zlib ライセンスなので、変えたことをここに書いておく）
#   1. 描くたびに新しい入れ物で送る（glBufferData）＋送った回数を数える … Android 版と同じ
#   2. iOS の画面は FBO の 0 番ではないので、「0 番に戻す」所を takeScreenFbo（take_ios.m）に変える
if ! grep -q takeScreenFbo "$SRC/rlgl.h"; then
  perl -pi -e 's/glBufferSubData\(GL_ARRAY_BUFFER, 0, (RLGL\.State\.vertexCounter[^,]*), (batch->[^;]*)\);/glBufferData(GL_ARRAY_BUFFER, $1, $2, GL_STREAM_DRAW);/;
    s|^    // Update batch vertex buffers$|    takeFlushes++;|;
    s/glBindFramebuffer\(GL_FRAMEBUFFER, 0\)/glBindFramebuffer(GL_FRAMEBUFFER, takeScreenFbo)/;
    s/glBindFramebuffer\((GL_FRAMEBUFFER|target), (id|framebuffer)\)/glBindFramebuffer($1, $2 ? $2 : takeScreenFbo)/' "$SRC/rlgl.h"
fi
count() { [ "$(grep -c -- "$1" "$SRC/rlgl.h")" = "$2" ] || { echo "まちがい: rlgl.h を変えられていない（$1 が $2 か所のはず）" >&2; exit 1; }; }
count 'GL_STREAM_DRAW);$' 4
count 'takeFlushes++' 1
count 'takeScreenFbo' 11
count 'glBindFramebuffer(GL_FRAMEBUFFER, 0)' 0

FLAGS=(-O2 -fno-strict-aliasing -w -DPLATFORM_IOS -DGRAPHICS_API_OPENGL_ES3 -DSUPPORT_MODULE_RAUDIO=0 -I"$SRC")
if [ "$MODE" = check ]; then
  SDK="$(xcrun --sdk macosx --show-sdk-path)"
  FLAGS+=(-target x86_64-apple-ios17.0-macabi -isysroot "$SDK" -iframework "$SDK/System/iOSSupport/System/Library/Frameworks" -I"${TAKE_CHECK_HEADERS:?代わりのヘッダーの場所}")
else
  SDK="$(xcrun --sdk "$SDKNAME" --show-sdk-path)"
  FLAGS+=(-target "$TARGET" -isysroot "$SDK" -I"$HERE/ios-gl")
fi

objs=()
for f in "$SRC"/{rshapes,rtextures,rtext,rmodels}.c "$HERE/take_ios.m"; do
  o="$OBJ/$(basename "${f%.*}").o"
  case "$f" in
    *.m) xcrun clang -c "$f" -o "$o" -std=gnu11 -fobjc-arc -Wno-everything -Werror=implicit-function-declaration -Werror=objc-method-access "${FLAGS[@]}" ;;
    *) xcrun clang -c "$f" -o "$o" -std=gnu11 "${FLAGS[@]}" ;;
  esac
  objs+=("$o")
done
if [ "$MODE" = check ]; then echo "コンパイルだけ確認 OK（動くものは作っていない）"; exit 0; fi

# raylib.framework（中身が1つの、いちばん小さい形）
OUT="$LIBS/raylib.framework"
rm -rf "$OUT"; mkdir -p "$OUT"
xcrun clang -target "$TARGET" -isysroot "$SDK" -dynamiclib -install_name @rpath/raylib.framework/raylib -o "$OUT/raylib" "${objs[@]}" \
  -framework UIKit -framework Foundation -framework CoreFoundation -framework QuartzCore -framework CoreGraphics -framework OpenGLES
xcrun strip -x "$OUT/raylib"
cat > "$OUT/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>raylib</string>
  <key>CFBundleIdentifier</key><string>io.github.takerai2708.taketaiko.raylib</string>
  <key>CFBundleName</key><string>raylib</string>
  <key>CFBundlePackageType</key><string>FMWK</string>
  <key>CFBundleShortVersionString</key><string>6.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>MinimumOSVersion</key><string>16.0</string>
</dict></plist>
PLIST
xcrun nm -gU "$OUT/raylib" > "$WORK/names.txt"
for s in TakeCreateController TakeNextTouch TakeNowNs InitWindow LoadRenderTexture; do
  grep -q " _$s$" "$WORK/names.txt" || { echo "まちがい: raylib.framework に $s がない" >&2; exit 1; }
done

# BASS の xcframework には、実機用とシミュレーター用の両方が入っている
if [ "$MODE" = sim ]; then ls -l "$LIBS"; exit 0; fi

# BASS（un4seen。収入の無い個人の配布は無料）。リポジトリには入れず、公式から取る
for z in bass:bass24 bassmix:bassmix24; do
  name="${z%%:*}"
  curl -sSfL --retry 3 -o "$WORK/$name-ios.zip" "https://www.un4seen.com/files/${z##*:}-ios.zip"
  shasum -a 256 "$WORK/$name-ios.zip"
  rm -rf "$WORK/$name" "$LIBS/$name.xcframework"
  unzip -qo "$WORK/$name-ios.zip" -d "$WORK/$name"
  cp -R "$WORK/$name/$name.xcframework" "$LIBS/"
done
ls -l "$LIBS"
