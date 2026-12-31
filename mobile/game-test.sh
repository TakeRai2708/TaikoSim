#!/usr/bin/env bash
# エミュレーターで、本体の Android 版を通しで動かす：起動 → 名前 → モード → 選曲 → 演奏 → 結果 → ログを出す
set -uo pipefail
python3 -m pip install -q --break-system-packages pillow
APP=io.github.takerai2708.taketaiko
DIR=/sdcard/Android/data/$APP/files     # ゲームのデータ
INBOX=/sdcard/Android/media/$APP       # PC から置く所
mkdir -p shots; failed=0
bad() { echo "まちがい：$1"; failed=1; }
notes() { adb logcat -d -s TakeTaiko:I; }
scene() { notes | grep -oE '画面 [A-Za-z]+Scene' | tail -1 | cut -d' ' -f2; }
wait_scene() { for _ in $(seq 1 "$2"); do [ "$(scene)" = "$1" ] && return 0; sleep 1; done; return 1; }
shot() { adb exec-out screencap -p > "shots/game-$1.png"; }
adb shell settings put secure immersive_mode_confirmations confirmed

# 試し用の曲（ピッという音と、簡単な譜面）
python3 - <<'PY'
import math, os, struct, wave
os.makedirs('song/01', exist_ok=True)
w = wave.open('song/01/a.wav', 'wb'); w.setnchannels(1); w.setsampwidth(2); w.setframerate(44100)
w.writeframes(b''.join(struct.pack('<h', int(9000 * math.sin(i * 2 * math.pi * 880 / 44100) * math.exp(-(i % 22050) / 1500))) for i in range(44100 * 22))); w.close()
open('song/01/a.tja', 'w', encoding='utf-8-sig').write('TITLE:ためしの曲\nBPM:120\nWAVE:a.wav\nOFFSET:-1\n\nCOURSE:Oni\nLEVEL:5\n\n#START\n' + '1020102010201120,\n' * 8 + '#END\n')
PY
# 曲は zip で置く（開いたときに取り出して、zip は消えるはず）
python3 - <<'PY'
import zipfile
with zipfile.ZipFile('曲_ためし.zip', 'w') as z:
    z.writestr('01 ためし/box.def', '#TITLE:ためし\n'.encode('utf-8-sig'))
    for n in ('a.wav', 'a.tja'): z.write('song/01/' + n, '01 ためし/ためしの曲/' + n)
PY
# PC から入れる道具（tools/phone/Send-Phone.ps1）を、このエミュレーターで本当に動かす：アプリを入れる → zip をコピー → 開く
mkdir -p "phone/Songs" "phone/Skins"; mv 曲_ためし.zip "phone/Songs/05 ためし's ～曲～.zip"
adb install -r TakeTaiko.apk | tail -1; adb shell mkdir -p "'$INBOX/Songs/02 フォルダのまま/あ'" "$INBOX/Skins/TaikoSim-Simple/Image/01.Entry"   # 入れる前だと、置く所を作れない
# S25 Ultra で起きた形：前から置いてあって、アプリのものではない絵がある／フォルダのまま置いた曲もある
adb push TakeTaikoSimulator/Skins/TaikoSim-Simple/Image/01.Entry/CreditBar.png "$INBOX/Skins/TaikoSim-Simple/Image/01.Entry/CreditBar.png" | tail -1
adb push song/01/. "$INBOX/Songs/02 フォルダのまま/あ/" | tail -1
adb shell ls "'$INBOX/Songs/02 フォルダのまま/あ'" | grep -q a.tja || { echo 'まちがい：試験の準備で、曲を置けていない'; exit 1; }
adb logcat -c
pwsh -NoProfile -File tools/phone/Send-Phone.ps1 -From "$PWD/phone" -Apk "$PWD/TakeTaiko.apk" -Adb "$(command -v adb)" -Pick all || { echo 'まちがい：PC から入れる道具が止まった'; exit 1; }

SIZE="$(adb shell wm size | tail -1 | grep -oE '[0-9]+x[0-9]+')"; S="${SIZE%x*}"; L="${SIZE#*x}"
tap() { adb shell input tap $(((L - S * 16 / 9) / 2 + S * $1 / 1080)) $((S * $2 / 1080)); }   # 1920×1080 の座標
hold() { local x=$(((L - S * 16 / 9) / 2 + S * $1 / 1080)) y=$((S * $2 / 1080)); adb shell input swipe $x $y $x $y "$3"; }   # 長押し
back() { tap -105 100; }; pressed() { notes | grep -q "ボタン $1" || bad "ボタンが効かない：$1"; }
state() { notes | grep -oE '\[Android\] (止まっている|動いている)' | tail -1 | cut -d' ' -f2; }
# エントリー → モード選択
to_mode() {
  for n in $(seq 1 40); do
    [ "$(scene)" = EntryScene ] || break
    if notes | grep -q '文字入力の窓' && [ -z "${named:-}" ]; then named=1; sleep 2; shot 2-name; adb shell input text Take; sleep 1; adb shell input keyevent KEYCODE_ENTER; sleep 3; fi
    if [ $((n % 2)) = 1 ]; then don; else ka_left; fi; sleep 2
  done
  wait_scene ModeSelectScene 20 || bad 'モード選択まで行かない'
}
don() { tap 1060 900; }; ka_left() { tap 170 700; }; ka_right() { tap 1750 700; }

wait_scene EntryScene 120 || bad '最初の画面まで行かない'
notes | grep -E '回目|お知らせ|移した|取り出した' | cut -c1-300
sleep 3; shot 1-entry
adb shell "ls $INBOX/Songs $DIR/Songs"; { adb shell ls "$INBOX/Songs" | grep -q zip || [ -n "$(adb shell find "'$INBOX/Songs/02 フォルダのまま'" -type f 2>/dev/null | grep -v 'No such')" ]; } && bad '置いたものが残っている'
adb shell ls -R "'$DIR/Songs/02 フォルダのまま'" | grep -q a.tja || bad 'フォルダのまま置いた曲が移っていない'
notes | grep -q '取り出せなかった\|移せなかった' && bad '移せないものがあった'
adb shell ls "'$DIR/Songs/01 ためし/ためしの曲'" | grep -q a.tja || bad 'zip の中身が出ていない'
# 設定：右上の「設定」で開いて、7ページを全部見る。太鼓の大きさと振動を変える
tap 2025 100; sleep 7; pressed Settings
for n in 0 1 2 3 4 5 6; do tap 165 $((110 + 145 * n)); sleep 1; shot "1a-settings$n"; done
tap 165 110; sleep 1; tap 1645 160; sleep 1; tap 1645 160; sleep 1; tap 1650 970; sleep 1; shot 1a-drum
# 「演奏」：ドパガキ仕様を ON にすると長くなるので、なぞってスクロールして、戻して OFF にする
tap 165 545; sleep 1; tap 1700 740; sleep 2; shot 1b-settings
drag() { adb shell input swipe $((L / 2 - 200)) $((S * $1 / 100)) $((L / 2 - 200)) $((S * $2 / 100)) 300; sleep 2; }
drag 80 30; shot 1c-scrolled; drag 30 80; drag 30 80; tap 1700 740; sleep 1
# 「画面」：結果を全部スクショする（いちばん下の行）を ON にする
tap 165 255; sleep 1; drag 80 20; tap 1700 985; sleep 1; shot 1d-shot
notes | grep -q '設定.* FPS' || bad '設定が開いていない'
back; sleep 2
CONFIG="$(adb shell "cat $DIR/Config/GameConfig.json" | tr -d ' \r')"
for want in '"TouchDrumSize":110' '"TouchVibration":true' '"DopagakiMode":false' '"ResultShotEvery":true'; do echo "$CONFIG" | grep -q "$want" || bad "設定が保存されていない：$want"; done
to_mode
sleep 3; shot 3-mode; don
wait_scene SongSelectScene 30 || bad '選曲まで行かない'
sleep 4; shot 4-songs
# さがす：文字の窓が出る → 閉じて、選曲に戻る
asked=$(notes | grep -c '文字入力の窓'); tap 2025 300; sleep 4; pressed Search; shot 4b-search
[ "$(notes | grep -c '文字入力の窓')" -gt "$asked" ] || bad 'さがすで文字の窓が出ない'
adb shell input text zz; sleep 1; adb shell input keyevent KEYCODE_ENTER; sleep 4; shot 4c-search   # 当てはまる曲が無いので、検索の板は開いたまま
# 検索の板：ジャンルを開いて選んでも、文字の窓が勝手に出ない（太鼓も出ない）。「文字」では、前の字が出ている窓が開く
asked=$(notes | grep -c '文字入力の窓'); tap 1468 418; sleep 2; shot 4c2-genre; tap 1468 581; sleep 4; shot 4c3-picked
[ "$(notes | grep -c '文字入力の窓')" = "$asked" ] || bad 'ジャンルを選んだら文字の窓が勝手に出た'
[ "$(scene)" = SongSelectScene ] || bad '検索の板から出てしまった'
tap 2025 170; sleep 4; pressed Text; adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; adb shell cat /sdcard/ui.xml | grep -q 'text="zz"' || bad '文字の窓に、前の字が出ていない'
adb shell input text yy; sleep 1; adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; adb shell cat /sdcard/ui.xml | grep -q 'text="yy"' || bad '打った字に入れかわらない'
adb shell input keyevent KEYCODE_ENTER; sleep 4; shot 4c4-replaced
back; sleep 3; shot 4d-songs
for _ in 1 2 3; do
  don; sleep 4; [ "$(scene)" = SongSelectScene ] || break
  if [ -z "${liked:-}" ]; then liked=1; tap 2025 480; sleep 2; pressed Favorite; shot 4e-favorite; fi
  don; sleep 4; shot 5-course
  if [ -z "${opened:-}" ]; then opened=1; tap 2025 300; sleep 2; pressed Option; shot 5b-option; back; sleep 2; fi
  for _ in 1 2 3 4 5; do ka_right; sleep 1; done
  don; wait_scene PlayScene 20 && break
done
wait_scene PlayScene 5 || bad '演奏まで行かない'
sleep 3; tap -105 100; sleep 1; [ "$(state)" = 止まっている ] && bad '「もどる」に短くさわっただけで止まった'
hold -105 100 1200; sleep 2; shot 6a-pause; [ "$(state)" = 止まっている ] || bad '「もどる」の長押しで止まらない'
tap 960 486; sleep 3; [ "$(state)" = 動いている ] || bad '「つづける」をさわっても続かない'
hold 2025 100 1200; sleep 2; pressed Retry
for n in $(seq 1 60); do if [ $((n % 2)) = 1 ]; then don; else ka_right; fi; [ $n = 12 ] && shot 6-play; [ "$(scene)" = PlayScene ] || break; done
wait_scene ResultScene 60 || bad '結果まで行かない'
sleep 5; shot 7-result
# 結果の画面が「写真」に入る →「リプレイ」→「戻る」→「もう一度」で同じ曲がまた始まる
for _ in $(seq 1 30); do adb shell ls /sdcard/Pictures/TakeTaiko 2>/dev/null | grep -q png && break; sleep 1; done
adb shell ls -l /sdcard/Pictures/TakeTaiko | tail -2; adb shell ls /sdcard/Pictures/TakeTaiko | grep -q png || bad '結果の画面が「写真」に入っていない'
shot 7-result2; tap 2025 100; wait_scene PlayScene 30 || bad '「もう一度」で始まらない'; pressed Extra0; sleep 2; shot 7-again

# 音だけ軽くした同じ曲の zip を送っても、記録が残るか（曲の見分け方は .tja の場所なので、残るはず）
records() { adb shell "find $DIR/Config -name SongHistory.json -exec cat {} \\;" | python3 -c 'import json,sys; d=json.JSONDecoder(); s=sys.stdin.read().lstrip("\ufeff"); print(json.dumps(d.raw_decode(s)[0].get("Records"), ensure_ascii=False) if s.strip() else "")'; }
kept="$(records)"; echo "記録：$kept"; echo "$kept" | grep -q Score || bad '演奏の記録ができていない'
python3 - <<'PY'
import wave, zipfile
a = wave.open('song/01/a.wav'); data = a.readframes(a.getnframes()); b = wave.open('light.wav', 'wb'); b.setnchannels(1); b.setsampwidth(2); b.setframerate(22050)
b.writeframes(b''.join(data[i:i + 2] for i in range(0, len(data), 4))); b.close()
with zipfile.ZipFile('light.zip', 'w') as z: z.write('light.wav', '01 ためし/ためしの曲/a.wav'); z.write('song/01/a.tja', '01 ためし/ためしの曲/a.tja')
PY
adb shell am force-stop $APP; adb push light.zip "/sdcard/Android/media/$APP/Songs/01 軽い曲.zip" >/dev/null

# 上書きで入れ直しても（アプリの更新）、また始められるか
adb install -r TakeTaiko.apk | tail -1; adb logcat -c
# スキンの「足りない分だけ」の zip も送る：入っているスキンには足して、入っていないスキンのは送らない
mkdir -p phone2/Skins; python3 -c "
import zipfile
for n in ('TaikoSim-Simple', 'Nai'): zipfile.ZipFile(f'phone2/Skins/{n}_追加.zip', 'w').writestr(n + '/Image/Anime.aup2', 'x')"
# こわれた zip：お知らせが出る →「もう一度」→ また出る →「このまま始める」
printf 'zip ではない' > broken.zip; adb push broken.zip "/sdcard/Android/media/$APP/Songs/06 こわれた.zip" >/dev/null
pwsh -NoProfile -File tools/phone/Send-Phone.ps1 -From "$PWD/phone2" -Adb "$(command -v adb)" -Pick fix || bad '足りない分を送れない'
told() { adb logcat -d -s TakeTaiko:I | grep -c '準備のお知らせ：06 こわれた'; }
W=$((1080 * L / S)); BW=$(((W - 850) / 2)); press() { adb shell input tap $((S * $1 / 1080)) $((S * 903 / 1080)); }
for _ in $(seq 1 60); do [ "$(told)" -ge 1 ] && break; sleep 1; done; [ "$(told)" -ge 1 ] || bad 'こわれた zip のお知らせが出ない'
sleep 2; shot 7a-problem; press $((710 + BW / 2)); for _ in $(seq 1 90); do [ "$(told)" -ge 2 ] && break; sleep 1; done; sleep 2; [ "$(told)" -ge 2 ] || { bad '「もう一度」が効かない'; shot 7b-again; notes | grep -E 'Android' | tail -25; }
press $((740 + BW * 3 / 2)); adb shell rm -f "'/sdcard/Android/media/$APP/Songs/06 こわれた.zip'"
wait_scene EntryScene 60 || { bad '更新したあと始まらない'; adb shell dumpsys window | grep mCurrentFocus; }; shot 8-update
[ "$(adb shell "stat -c %s '$DIR/Songs/01 ためし/ためしの曲/a.wav'" | tr -d '\r')" = "$(stat -c %s light.wav)" ] || bad '軽い音に入れかわっていない'
[ "$(records)" = "$kept" ] || bad "曲を入れかえたら記録が変わった：$(records)"
adb shell ls "$DIR/Skins/TaikoSim-Simple/Image" | grep -q Anime.aup2 || bad '足りない分が入っていない'
adb shell ls "$DIR/Skins" | grep -q Nai && bad '入っていないスキンの分まで入った'

# 特訓モード：止める → 大きいボタン → つづける → 長押しで終わる
to_mode; sleep 3; ka_right; sleep 1; ka_right; sleep 2; shot 9-mode; don
wait_scene SongSelectScene 30 || bad '特訓の選曲まで行かない'
sleep 4; for _ in 1 2 3; do don; sleep 4; don; sleep 4; for _ in 1 2 3 4 5; do ka_right; sleep 1; done; don; wait_scene TrainingScene 20 && break; done
wait_scene TrainingScene 5 || bad '特訓まで行かない'
sleep 5; shot 9a-training; tap 2025 130; sleep 2; pressed Pause; [ "$(state)" = 止まっている ] || bad '「とめる」で止まらない'
tap 1381 700; sleep 1; tap 1381 700; sleep 1; tap 1324 850; sleep 1; tap 745 990; sleep 1; shot 9b-stopped
tap 1650 990; sleep 2; shot 9c-menu; back; sleep 2
tap 2025 130; sleep 3; [ "$(state)" = 動いている ] || bad '「つづける」で続かない'; shot 9d-go
hold -105 100 2500; wait_scene SongSelectScene 20 || bad '特訓の「もどる」の長押しで終わらない'

# 着せ替え：名前を書きかえて「適用」。前の名前の後ろにくっつかないこと
sleep 3; back; wait_scene ModeSelectScene 20 || bad '特訓からモード選択に戻れない'
# リプレイ：太鼓が出ないので、下のボタンをさわって再生できる →「戻る」で一覧 → 削除の確認を「戻る」で閉じる
sleep 3; ka_right; sleep 2; don; wait_scene ReplayListScene 20 || bad 'リプレイの一覧に入れない'
sleep 4; shot 9e-replays; tap 1507 882; wait_scene PlayScene 30 || bad '「再生する」をさわっても始まらない'
sleep 6; tap 960 300; sleep 3; shot 9f-replay; back; wait_scene ReplayListScene 30 || bad 'リプレイの「戻る」で一覧に戻れない'
sleep 4; tap 1688 980; sleep 3; shot 9g-delete; back; sleep 2; [ "$(scene)" = ReplayListScene ] || bad '削除をさわっていない'
# 動画にする：設定 → 作る → 途中で「戻る」→「続ける」→ できあがったら「写真」に入る。中身（大きさ・長さ・音の始まり）も見る
made() { adb shell "cat $DIR/Logs/*/System/TaikoSim.log" | grep -aoE '\[動画\] .*(で作りました|作れませんでした).*' | tail -1; }
tap 1717 868; sleep 3; shot 9g-video-setup; tap 640 960; sleep 12; shot 9h-video; back; sleep 3; shot 9i-stop; back; sleep 2
for _ in $(seq 1 180); do [ -n "$(made)" ] && break; sleep 5; done
sleep 4; shot 9j-video-done; adb shell "cat $DIR/Logs/*/System/TaikoSim.log" | grep -a '動画' | cut -c1-250; made | grep -q 'で作りました' || bad '動画ができない'
adb pull /sdcard/Movies/TakeTaiko movies | tail -1; MP4="$(ls movies/*.mp4 2>/dev/null | head -1)"
if [ -n "$MP4" ]; then
  command -v ffprobe >/dev/null || { sudo apt-get update -qq; sudo apt-get install -y -qq ffmpeg >/dev/null; }
  ffprobe -v error -show_entries stream=codec_name,width,height,nb_frames,duration,start_time,color_space,color_range -of compact "$MP4"
  ffprobe -v error -select_streams v -show_entries stream=width,height -of csv=p=0 "$MP4" | grep -q 1920,1080 || bad '動画の大きさが違う'
  ffmpeg -v error -i "$MP4" -af silencedetect=noise=-45dB:d=0.3 -f null - 2>&1 | head -3; ffmpeg -v info -i "$MP4" -af silencedetect=noise=-45dB:d=0.3 -vn -f null - 2>&1 | grep silence_end | head -3 | tee sound.txt
  # 曲は、演奏画面が出て3秒後に始まる（PlayScene）。ずれは 15ms まで
  python3 -c "
import re; at = float(re.search(r'silence_end: ([0-9.]+)', open('sound.txt').read())[1]); print('曲の始まり', at, 'ずれ', round((at - 3) * 1000, 1), 'ms'); raise SystemExit(abs(at - 3) > 0.015)" || bad '動画の音がずれている'
  ffmpeg -v error -ss 8 -i "$MP4" -frames:v 1 shots/game-9k-frame.png; ffmpeg -v error -sseof -4 -i "$MP4" -frames:v 1 shots/game-9l-result.png; cp "$MP4" shots/made.mp4
else bad '動画が「写真」に入っていない'; fi
adb shell "ls $DIR/../cache/Video 2>/dev/null"; back; sleep 2; [ "$(scene)" = ReplayListScene ] || bad '動画のポップアップから戻れない'
back; wait_scene ModeSelectScene 20 || bad 'リプレイからモード選択に戻れない'
sleep 3; ka_right; sleep 2; don; wait_scene DressingScene 20 || bad '着せ替えに入れない'
sleep 4; shot 10-dressing; for n in 1 2 3; do tap 165 $((118 + 160 * n)); sleep 2; shot "10-dressing$n"; done
tap 1141 116; sleep 4; adb shell input text Taro; sleep 1; adb shell input keyevent KEYCODE_ENTER; sleep 4; shot 10a-name
tap 2025 150; sleep 3; pressed Apply; shot 10b-applied
adb shell "find $DIR -name NamePlateConfig.json -exec grep -H '\"name\"' {} \;" > names.txt; cat names.txt; grep -q '"Taro"' names.txt || bad '着せ替えの名前が保存されていない'
back; wait_scene ModeSelectScene 20 || bad '着せ替えから戻れない'
# タイミング調整：太鼓を出さないで「はじめる」をさわれる → 測っている間は太鼓が出る →「戻る」
sleep 2; tap 2025 100; sleep 3; tap 165 545; sleep 1; tap 1700 65; wait_scene TimingCalibrationScene 20 || bad 'タイミング調整に入れない'
sleep 3; shot 11-timing; tap 1330 848; sleep 4; shot 11a-timing
back; sleep 3; [ "$(scene)" = TimingCalibrationScene ] || bad '「はじめる」で測り始めていない'   # 測っている間の「戻る」は、測るのをやめるだけ
back; wait_scene ModeSelectScene 20 || bad 'タイミング調整から戻れない'

notes | grep -E '振動' || bad '振動の準備をしていない'
adb shell dumpsys vibrator_manager 2>/dev/null | grep -i takerai | tail -3
echo '--- ゲームのログ（TakeTaiko）'; notes | cut -c1-400 | tail -30
echo '--- ゲームのログのファイル'; adb shell "ls -R $DIR/Logs | head; cat $DIR/Logs/*/System/TaikoSim.log" > shots/game-log.txt; grep -vE '重さ' shots/game-log.txt | cut -c1-250 | head -90
python3 - <<'PY' || bad 'なぞってもスクロールしていない'
from PIL import Image, ImageChops, ImageStat
a, b = (Image.open(f'shots/game-{n}.png').convert('L') for n in ('1b-settings', '1c-scrolled'))
w, h = a.size; box = (w // 3, h // 5, w // 2, h * 4 // 5)
d = ImageStat.Stat(ImageChops.difference(a.crop(box), b.crop(box))).mean[0]; print('スクロールの前と後の差', d); raise SystemExit(d < 3)
PY
echo '--- 落ちた記録'; adb logcat -d > shots/game-logcat.txt; grep -E 'Abort message|DEBUG *: +#0[0-9]|JNI DETECTED' shots/game-logcat.txt | sort | uniq -c | head -20; grep -E 'FATAL|AndroidRuntime: [^>]|Fatal signal|DllNotFound|UnsatisfiedLink|ANR in|raylib *: (WARN|ERR)|WARNING:|止まった' shots/game-logcat.txt | grep -v 'monkey' | tail -30
adb shell pidof "$APP" >/dev/null || bad '落ちた'
grep -q 'エラー\]' shots/game-log.txt && bad 'ログにエラーがある'
[ $failed = 0 ] && echo 'OK：起動から結果まで通った'
exit $failed
