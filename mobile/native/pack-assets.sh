#!/usr/bin/env bash
# Android 版の APK に入れる素材（フォント・シンプルスキン・打音・ライセンス）を1つの zip にする。APK の中で最初に取り出す
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$HERE/libs"
cd "$HERE/../../TakeTaikoSimulator"
# git に入っているものだけ（手元に置いた他のスキン・曲を、まちがって入れないように）
git ls-files -z -- Assets/Fonts Skins/TaikoSim-Simple HitSounds THIRD-PARTY-NOTICES.txt | xargs -0 zip -q -FS "$HERE/libs/bundle.zip"
ls -l "$HERE/libs/bundle.zip"
