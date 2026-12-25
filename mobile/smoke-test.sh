#!/usr/bin/env bash
# エミュレーターで：入れる → 起動 → 太鼓を叩く → 通知を引き下げる → ほかの画面に行って戻る → 動いていたか確かめる
set -uo pipefail
APP=io.github.takerai2708.taketaiko.probe
mkdir -p shots
frames() { adb logcat -d -s TakeTaiko:I | grep -c '動いてる'; }
focus() { adb shell dumpsys window | grep -E 'mCurrentFocus' | head -1; }
bad() { echo "まちがい：$1"; failed=1; }
failed=0
adb shell settings put secure immersive_mode_confirmations confirmed   # 「全画面で表示中」の案内を出さない（スマホでは最初に1回だけ出る）
adb install -r TakeTaiko-Probe.apk || exit 1

# 止まっている間に、各スレッドが何をしているかを残す
stacks() {
  local pid; pid="$(adb shell pidof "$APP")"; adb root >/dev/null; sleep 3
  echo "--- 止まっているところ pid=$pid　$(focus)"; adb shell debuggerd -b "$pid" > shots/stacks.txt 2>&1
  grep -v '^$' shots/stacks.txt | sed -E 's/\(BuildId: [0-9a-f]+\)//' | head -260
  echo '--- アプリのログ'; adb logcat -d --pid="$pid" | tail -60
  echo '--- 重いもの'; adb shell top -b -n1 -m 8 | head -16
}
# たまにしか起きない「起動で固まる」を見つけるため、何度も起動する
for n in $(seq 1 20); do
  adb shell am force-stop "$APP"; adb logcat -c
  adb shell monkey -p "$APP" -c android.intent.category.LAUNCHER 1 >/dev/null 2>&1
  for i in $(seq 1 20); do [ "$(frames)" -ge 1 ] && break; sleep 1; done
  if [ "$(frames)" -lt 1 ]; then bad "$n 回目の起動で固まった"; stacks; break; fi
done
[ $failed = 0 ] && echo "起動 20回とも動いた"
adb shell am force-stop "$APP"; adb logcat -c
adb shell monkey -p "$APP" -c android.intent.category.LAUNCHER 1 >/dev/null 2>&1
for i in $(seq 1 30); do [ "$(frames)" -ge 3 ] && break; sleep 1; done
echo "起動して $i 秒　$(focus)"
[ "$(frames)" -ge 3 ] || bad '叩く前に画面が動いていない'
adb exec-out screencap -p > shots/1-start.png
SIZE="$(adb shell wm size | tail -1 | grep -oE '[0-9]+x[0-9]+')"; S="${SIZE%x*}"; L="${SIZE#*x}"   # 横向きなので長いほうが横
adb shell input tap $((L * 45 / 100)) $((S * 90 / 100)); adb shell input tap $((L * 55 / 100)) $((S * 90 / 100)); adb shell input tap $((L * 22 / 100)) $((S * 75 / 100))
sleep 1; adb exec-out screencap -p > shots/2-hit.png

# ログを出す：ダウンロードに保存されて、共有画面が開くか（ボタンは 1920×1080 の (1510, 70)）
adb shell rm -f '/sdcard/Download/TakeTaiko-log-*'
adb shell input tap $(((L - S * 16 / 9) / 2 + S * 1510 / 1080)) $((S * 70 / 1080)); sleep 4
echo "ログを出した　$(focus)"; adb exec-out screencap -p > shots/4-share.png
adb shell 'cat /sdcard/Download/TakeTaiko-log-*.txt' > shots/exported.txt; echo '--- 出てきたログ'; head -40 shots/exported.txt
grep -q 'まとめ' shots/exported.txt || bad 'ログが保存されていない'
adb shell dumpsys window | grep mCurrentFocus | grep -qiE 'chooser|resolver' || bad '共有画面が開いていない'
adb shell input keyevent KEYCODE_BACK; sleep 2

a=$(frames); adb shell cmd statusbar expand-notifications; sleep 4; echo "通知を引き下げた　$(focus)"; b=$(frames)
adb shell cmd statusbar collapse; [ "$b" -gt "$a" ] || bad '通知を引き下げたら止まった'

adb shell input keyevent KEYCODE_HOME; sleep 3; a=$(frames); sleep 3; b=$(frames)
[ "$b" -eq "$a" ] || bad '裏に回っても動き続けている（電池を使う）'
adb shell monkey -p "$APP" -c android.intent.category.LAUNCHER 1 >/dev/null 2>&1; sleep 5
[ "$(frames)" -gt "$b" ] || bad '戻ったあと動いていない'
adb exec-out screencap -p > shots/3-back.png

# 見た目の設定（ナビゲーションバー）を変えて、Android に画面を作り直させる。固まらずに開き直せるか
off="$(adb shell cmd overlay list android | tr -d '\r' | grep -oE '\[ \] com.android.internal.systemui.navbar.[a-z]+' | awk '{print $3}' | head -1)"
old="$(adb shell pidof "$APP")"; adb shell cmd overlay enable-exclusive --category "$off"; sleep 8
a=$(frames); sleep 3; b=$(frames); echo "作り直し（$off） pid $old → $(adb shell pidof "$APP")　$(focus)"
[ "$b" -gt "$a" ] || { bad '画面を作り直したあと動いていない'; stacks; }
echo '--- 作り直しの記録'; adb logcat -d -b events | grep -E 'wm_relaunch|wm_destroy_activity' | grep taketaiko | tail -8

adb logcat -d > shots/logcat.txt
echo '--- TakeTaiko のログ'; grep -E ' TakeTaiko ?:| raylib ?:' shots/logcat.txt | tail -70
echo '--- 落ちた記録'; grep -E 'FATAL|AndroidRuntime|Fatal signal|DEBUG   :|DllNotFound|UnsatisfiedLink|ANR in' shots/logcat.txt | tail -40
adb shell pidof "$APP" >/dev/null || bad '落ちた'
[ "$(grep -c '叩いた' shots/logcat.txt)" -ge 3 ] || bad 'タッチが届いていない'

# 絵が本当に出ているか：太鼓の面（クリーム色）と背景（えんじ色）の色を見る
python3 -m pip install -q --break-system-packages pillow
python3 - <<'PY' || failed=1
from PIL import Image
ok = True
for name in ('1-start', '2-hit', '3-back'):
    im = Image.open(f'shots/{name}.png').convert('RGB'); w, h = im.size
    s = min(w / 1920, h / 1080); at = lambda x, y: im.getpixel((int((w - 1920 * s) / 2 + x * s), int((h - 1080 * s) / 2 + y * s)))
    skin, back = at(860, 900), at(500, 700)
    good = max(abs(a - b) for a, b in zip(back, (74, 18, 40))) < 12 and skin[0] > 200
    ok &= good; print(name, im.size, '太鼓の面', skin, '背景', back, 'OK' if good else 'まちがい')
raise SystemExit(not ok)
PY
[ $failed = 0 ] && echo 'OK：起動・描画・タッチ・通知・切り替えて戻る'
exit $failed
