#!/usr/bin/env bash
# エミュレーターで：入れる → 起動 → 太鼓を叩く → 画面とログを残す → 動いていたか確かめる
set -uo pipefail
APP=io.github.takerai2708.taketaiko.probe
mkdir -p shots
adb install -r TakeTaiko-Probe.apk || exit 1
adb logcat -c
adb shell monkey -p "$APP" -c android.intent.category.LAUNCHER 1 >/dev/null
for _ in $(seq 1 40); do adb logcat -d -s TakeTaiko:I | grep -q '動いてる' && break; sleep 2; done
adb exec-out screencap -p > shots/1-start.png
SIZE="$(adb shell wm size | tail -1 | grep -oE '[0-9]+x[0-9]+')"; S="${SIZE%x*}"; L="${SIZE#*x}"   # 横向きなので長いほうが横
adb shell input tap $((L * 45 / 100)) $((S * 90 / 100)); adb shell input tap $((L * 55 / 100)) $((S * 90 / 100)); adb shell input tap $((L * 22 / 100)) $((S * 75 / 100))
sleep 1; adb exec-out screencap -p > shots/2-hit.png
# ほかの画面に行って戻る
adb shell input keyevent KEYCODE_HOME; sleep 2
adb shell monkey -p "$APP" -c android.intent.category.LAUNCHER 1 >/dev/null; sleep 3
adb exec-out screencap -p > shots/3-back.png
adb logcat -d > shots/logcat.txt
echo '--- TakeTaiko のログ'; grep -E ' TakeTaiko ?:| raylib ?:' shots/logcat.txt | tail -60
echo '--- 落ちた記録'; grep -E 'FATAL|AndroidRuntime|Fatal signal|DEBUG   :|monodroid|DllNotFound|UnsatisfiedLink' shots/logcat.txt | tail -40
adb shell pidof "$APP" >/dev/null || { echo '起動したあと落ちた'; exit 1; }
grep -q '動いてる' shots/logcat.txt || { echo '画面が動き始めなかった'; exit 1; }
[ "$(grep -c '叩いた' shots/logcat.txt)" -ge 3 ] || { echo 'タッチが届いていない'; exit 1; }
echo 'OK：起動・描画・タッチ・切り替えて戻る'
