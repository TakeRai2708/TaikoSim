#!/usr/bin/env bash
# TakeTaiko の iPhone・iPad 版。使い方：./mobile/GameIos/build.sh [install|unsigned|ipa]（説明は README.md）
HERE="$(cd "$(dirname "$0")" && pwd)"
[ -f "$HERE/../native/libs/bundle.zip" ] || bash "$HERE/../native/pack-assets.sh" || exit 1
exec bash "$HERE/../SharedIos/build.sh" "$HERE/TakeTaiko.iOS.csproj" "$@"
