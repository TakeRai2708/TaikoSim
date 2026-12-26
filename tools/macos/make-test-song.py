#!/usr/bin/env python3
"""音・キー・タイミングを確かめるための、自作の短い曲（約36秒）を作る
  使い方：python3 tools/macos/make-test-song.py [曲を入れるフォルダ]
  何も書かなければ 書類/TakeTaiko/Songs。1拍ごとに「ピッ」と鳴り、音符と重なる
"""
import array, math, os, sys, wave

RATE, BPM, LEAD, BARS = 44100, 120, 2.0, 16
BEAT = 60 / BPM
songs = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser("~/Documents/TakeTaiko/Songs")
folder = os.path.join(songs, "00 テスト", "テストの曲")
os.makedirs(folder, exist_ok=True)

data = array.array("d", bytes(8 * int(RATE * (LEAD + BARS * 4 * BEAT + 2))))
def tone(at, freq, length, volume):
    start = int(at * RATE)
    for i in range(int(length * RATE)):
        t = i / RATE
        data[start + i] += volume * math.sin(2 * math.pi * freq * t) * min(1, t / .002) * math.exp(-5 * t / length)
ROOTS = [220.0, 174.61, 261.63, 196.0]   # ラ・ファ・ド・ソ（自作の簡単な伴奏）
for beat in range(-4, BARS * 4):         # 始まる前の4拍も鳴らす
    at = LEAD + beat * BEAT
    tone(at, 1760 if beat % 4 == 0 else 1320, .06, .35)
    if beat >= 0:
        root = ROOTS[beat // 4 % 4]
        tone(at, root, .45, .22)
        tone(at + BEAT / 2, root * (1.5 if beat % 2 else 2), .22, .12)
pcm = array.array("h", (int(max(-1, min(1, v)) * 32000) for v in data))
if sys.byteorder == "big": pcm.byteswap()
with wave.open(os.path.join(folder, "test.wav"), "wb") as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(pcm.tobytes())

EASY = ["1010", "1020", "1010", "1120"] * 3 + ["5008", "7008", "3040", "3000"]
ONI = ["1020102010201120", "1011201010112020"] * 6 + ["5000000000000080", "7000000000000080", "3000400030004000", "3000000000000000"]
def course(name, level, bars):
    assert len(bars) == BARS
    return f"COURSE:{name}\nLEVEL:{level}\nBALLOON:5\n\n#START\n" + "".join(b + ",\n" for b in bars) + "#END\n\n"
with open(os.path.join(folder, "test.tja"), "w", encoding="utf-8-sig") as f:
    f.write(f"TITLE:テストの曲\nSUBTITLE:--音とキーの確認用\nBPM:{BPM}\nWAVE:test.wav\nOFFSET:{-LEAD:g}\nDEMOSTART:2\n\n"
            + course("Easy", 1, EASY) + course("Oni", 5, ONI))
with open(os.path.join(songs, "00 テスト", "box.def"), "w", encoding="utf-8-sig") as f:
    f.write("#TITLE:テスト\n")
print("できました：" + folder)
