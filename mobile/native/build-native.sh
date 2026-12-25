#!/usr/bin/env bash
# Android 用の libraylib.so を作って、BASS と一緒に mobile/native/libs/<ABI>/ に置く（libs は git に入れない）
#   使うもの：Android NDK（ANDROID_NDK_ROOT）, git, curl, unzip
#   raylib は PC 版と同じ 6.0（Raylib-cs 8.1.0 と同じ版）、描画は OpenGL ES 3.0（PC の DirectX 11 用と同じ）
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
NDK="${ANDROID_NDK_ROOT:-${ANDROID_NDK_HOME:?ANDROID_NDK_ROOT がありません}}"
BIN="$NDK/toolchains/llvm/prebuilt/linux-x86_64/bin"
GLUE="$NDK/sources/android/native_app_glue"
API=29
WORK="$HERE/.work"; LIBS="$HERE/libs"
mkdir -p "$WORK"
[ -d "$WORK/raylib" ] || git -c advice.detachedHead=false clone -q --depth 1 --branch 6.0 https://github.com/raysan5/raylib.git "$WORK/raylib"
SRC="$WORK/raylib/src"
# raylib を少し変える（Android だけ。zlib ライセンスなので、変えたことをここに書いておく）：
#   描くたびに同じバッファへ上書き（glBufferSubData）すると、スマホの GPU は前の分を描き終わるまで待つ。
#   毎回新しい入れ物で送る（glBufferData）と待たない。送った回数も数える
if ! grep -q takeFlushes "$SRC/rlgl.h"; then
  sed -i -E 's/glBufferSubData\(GL_ARRAY_BUFFER, 0, (RLGL\.State\.vertexCounter[^,]*), (batch->[^;]*)\);/glBufferData(GL_ARRAY_BUFFER, \1, \2, GL_STREAM_DRAW);/; s|^    // Update batch vertex buffers$|    takeFlushes++;|' "$SRC/rlgl.h"
fi
[ "$(grep -c 'GL_STREAM_DRAW);$' "$SRC/rlgl.h")" = 4 ] && [ "$(grep -c 'takeFlushes++' "$SRC/rlgl.h")" = 1 ] || { echo "まちがい: rlgl.h を変えられていない" >&2; exit 1; }

for pair in arm64-v8a:aarch64 x86_64:x86_64; do
  abi="${pair%%:*}"; arch="${pair##*:}"
  mkdir -p "$LIBS/$abi" "$WORK/$abi"
  cc="$BIN/$arch-linux-android$API-clang"
  objs=()
  for f in "$SRC"/{rshapes,rtextures,rtext,rmodels}.c "$GLUE/android_native_app_glue.c" "$HERE/take_android.c"; do
    o="$WORK/$abi/$(basename "$f" .c).o"
    # -O2 -fno-strict-aliasing：-O3 だと描き先の画像を作れないことがあった（tools/angle-build/build.sh と同じ）
    "$cc" -c "$f" -o "$o" -std=gnu11 -O2 -fPIC -fno-strict-aliasing -w -D_GNU_SOURCE \
      -DPLATFORM_ANDROID -DGRAPHICS_API_OPENGL_ES3 -I"$SRC" -I"$GLUE"
    objs+=("$o")
  done
  # 16KB ページの端末でも読めるようにする（max-page-size）
  "$cc" -shared -o "$LIBS/$abi/libraylib.so" "${objs[@]}" -Wl,-soname,libraylib.so -u ANativeActivity_onCreate \
    -Wl,--no-undefined -Wl,-z,max-page-size=16384 -Wl,--build-id -llog -landroid -lEGL -lGLESv3 -lGLESv2 -lm
  "$BIN/llvm-strip" --strip-unneeded "$LIBS/$abi/libraylib.so"
  "$BIN/llvm-nm" -D --defined-only "$LIBS/$abi/libraylib.so" > "$WORK/$abi/names.txt"
  for s in ANativeActivity_onCreate TakeSetEntry TakeNextTouch InitWindow LoadRenderTexture; do
    grep -q " $s$" "$WORK/$abi/names.txt" || { echo "まちがい: $abi に $s がない" >&2; exit 1; }
  done
done

# BASS（un4seen。収入の無い個人の配布は無料）。リポジトリには入れず、ビルドのたびに公式から取る
for z in bass:bass24 bassmix:bassmix24; do
  name="${z%%:*}"
  curl -sSfL --retry 3 -o "$WORK/$name-android.zip" "https://www.un4seen.com/files/${z##*:}-android.zip"
  sha256sum "$WORK/$name-android.zip"
  unzip -qo "$WORK/$name-android.zip" -d "$WORK/$name"
  for abi in arm64-v8a x86_64; do
    so="$(find "$WORK/$name" -path "*/$abi/lib$name.so" | head -1)"
    [ -n "$so" ] || { echo "まちがい: $name の $abi がない" >&2; find "$WORK/$name" -name '*.so' >&2; exit 1; }
    cp "$so" "$LIBS/$abi/"
  done
done
ls -l "$LIBS"/*
