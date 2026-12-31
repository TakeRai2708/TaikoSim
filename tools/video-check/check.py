# video-check が作った動画の中身を調べる：python check.py <ffmpeg> <mp4> <秒> [fps] [高さ]
import subprocess, sys
import numpy as np

sys.stdout.reconfigure(encoding="utf-8")
ffmpeg, path, seconds = sys.argv[1], sys.argv[2], int(sys.argv[3])
fps = int(sys.argv[4]) if len(sys.argv) > 4 else 60
height = int(sys.argv[5]) if len(sys.argv) > 5 else 1080
size = f"{height * 16 // 9}x{height}"
info = subprocess.run([ffmpeg, "-hide_banner", "-i", path], capture_output=True, text=True, encoding="utf-8", errors="replace").stderr
print("\n".join(line.strip() for line in info.splitlines() if "Stream" in line or "Duration" in line))
bad = 0


def check(ok, what):
    global bad
    print(("PASS " if ok else "FAIL ") + what)
    bad += not ok


raw = subprocess.run([ffmpeg, "-loglevel", "error", "-i", path, "-vf", "scale=16:8:flags=area", "-pix_fmt", "rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", "-"], capture_output=True).stdout
frames = np.frombuffer(raw, np.uint8).reshape(-1, 8, 16, 3).astype(int)
sound = np.frombuffer(subprocess.run([ffmpeg, "-loglevel", "error", "-i", path, "-ac", "1", "-ar", "48000", "-f", "s16le", "-"], capture_output=True).stdout, np.int16).astype(int)
check("h264" in info and size in info and f"{fps} fps" in info, f"H.264・{size}・{fps}fps")
check("aac" in info and "48000 Hz, stereo" in info, "AAC・48kHz・ステレオ")
check(len(frames) == seconds * fps, f"コマの数 {len(frames)}")
check(abs(len(sound) / 48000 - seconds) < 0.1, f"音の長さ {len(sound) / 48000:.3f}秒")
for name, (y, x), want in (("左上 赤", (1, 3), (220, 30, 30)), ("右上 緑", (1, 12), (30, 200, 30)), ("左下 青", (6, 3), (30, 30, 220)), ("右下 灰", (6, 12), (128, 128, 128))):
    got = frames[fps // 2, y, x]
    check(max(abs(int(a) - b) for a, b in zip(got, want)) <= 12, f"{name} {tuple(int(v) for v in got)}")
for second in range(1, seconds):
    white = next((i for i in range(second * fps - fps // 3, second * fps + fps // 3) if frames[i].min() > 200), None)
    start = second * 48000 - 9600
    loud = np.nonzero(np.abs(sound[start:start + 19200]) > 3000)[0]
    if white is None or not len(loud):
        check(False, f"{second}秒の合図が無い（絵 {white}・音 {len(loud)}）")
        continue
    picture, beep = white / fps * 1000, (start + loud[0]) / 48
    check(abs(picture - beep) < 12, f"{second}秒：絵 {picture:.1f}ms 音 {beep:.1f}ms 差 {beep - picture:+.1f}ms")
print("全部PASS" if not bad else f"FAIL {bad}個")
sys.exit(bad > 0)
