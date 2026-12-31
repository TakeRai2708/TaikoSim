# 配る形の TakeTaiko.exe で、裏の動画作り（--make-video）を最初から最後まで試す：python worker_test.py <exe> <ffmpeg>
#   短い曲と、全部良のリプレイを作る → 裏で動かす → 途中で止める・続ける → できた mp4 を調べる
#   設定・記録・スキンに何も書いていないか、やめたとき・本体が落ちたときに片付くかも見る
import hashlib, math, os, re, struct, subprocess, sys, tempfile, threading, time, wave, zlib
from datetime import datetime, timezone
from pathlib import Path
import numpy as np

sys.stdout.reconfigure(encoding="utf-8")
exe, ffmpeg = Path(sys.argv[1]).resolve(), sys.argv[2]
app = exe.parent
bad = 0


def check(ok, what):
    global bad
    print(("PASS " if ok else "FAIL ") + what, flush=True)
    bad += not ok


# ----- 短い曲（1秒ごとに「ピッ」）と、リプレイ（Charts/Replay.cs の形） -----
song = Path(tempfile.mkdtemp()) / "ためしの曲"
song.mkdir()
with wave.open(str(song / "t.wav"), "wb") as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(48000)
    w.writeframes(b"".join(struct.pack("<hh", *([int(14000 * math.sin(i * 2 * math.pi * 1000 / 48000)) if i % 48000 < 2400 else 0] * 2)) for i in range(48000 * 8)))
tja = song / "a.tja"
tja.write_text("TITLE:ためし\nBPM:120\nWAVE:t.wav\nOFFSET:0\nCOURSE:Oni\nLEVEL:5\nBALLOON:\n#START\n1121,\n2212,\n1000,\n#END\n", encoding="utf-8")
notes = [(t * 500.0, c == "2") for t, c in enumerate("112122121") for _ in [0]]


def text(s):
    raw = s.encode("utf-8")
    assert len(raw) < 128
    return bytes([len(raw)]) + raw


ticks = lambda d: int((d - datetime(1, 1, 1, tzinfo=timezone.utc)).total_seconds()) * 10_000_000
head = b"TTRP" + bytes([1, 0]) + text("ためし") + text(str(tja))[:0]
key = str(tja).encode("utf-8")
head += (bytes([len(key)]) if len(key) < 128 else bytes([len(key) & 127 | 128, len(key) >> 7])) + key
head += bytes([32]) + hashlib.sha256(tja.read_bytes()).digest() + bytes([3]) + struct.pack("<i", 5)
head += struct.pack("<qi", ticks(datetime.now(timezone.utc)), 1) + text("ためし")
head += struct.pack("<qiiiii", 1000, 9, 0, 0, 0, 9) + bytes([1, 0]) + struct.pack("<iqi", 0, 0, 0)
head += struct.pack("<df", 1.0, 1.0) + bytes([0, 0, 0])
body = struct.pack("<i", 9) + bytes(int(ka) for _, ka in notes) + struct.pack("<i", 9)
body += b"".join(bytes([0 if ka else 1]) + struct.pack("<d", at) for at, ka in notes)
deflate = zlib.compressobj(9, zlib.DEFLATED, -15)
replay = song / "r.ttr"
replay.write_bytes(head + deflate.compress(body) + deflate.flush())

# グラフィックボードの無い試験機では OpenGL 3.3 が使えないので、DirectX 11（ANGLE）で動かす
config = app / "Config"
config.mkdir(exist_ok=True)
(config / "GameConfig.json").write_text('{"GraphicsBackend":"DirectX11","GraphicsOpenGLMigrated":true}', encoding="utf-8")
videos = Path(os.path.expandvars(r"%USERPROFILE%")) / "Videos" / "TakeTaiko"


def tree():
    return {str(p.relative_to(app)): (p.stat().st_size, p.stat().st_mtime_ns) for p in app.rglob("*") if p.is_file()}


class Worker:
    def __init__(self, options="60,24,1080,100,100,1,1"):
        self.lines, self.t0, self.stop = [], time.time(), False
        self.p = subprocess.Popen([str(exe), "--make-video", str(replay), str(tja), "0", "0", "1", "1", "アニメ", "FD92DF", options],
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, creationflags=0x08000000 if os.name == "nt" else 0)
        self.thread = threading.Thread(target=self.read, daemon=True)
        self.thread.start()

    def read(self):
        for raw in self.p.stdout:
            if self.stop: return
            line = raw.decode("utf-8", errors="replace").rstrip("\r\n")
            self.lines.append(line)
            if not line.startswith("\x01"): print("    " + line, flush=True)

    def send(self, s):
        self.p.stdin.write((s + "\n").encode()); self.p.stdin.flush()

    def status(self, kind="S"):
        found = [l[1:].split("\t") for l in list(self.lines) if l.startswith("\x01" + kind + "\t")]
        return found[-1] if found else None

    def seconds(self):
        s = self.status()
        return float(s[3]) if s else 0.0

    def wait(self, ok, limit):
        end = time.time() + limit
        while time.time() < end and not ok():
            if self.p.poll() is not None: time.sleep(0.5); return ok()
            time.sleep(0.05)
        return ok()


before = tree()
w = Worker()
check(w.wait(lambda: w.seconds() > 0.5, 240), f"作り始めた（{time.time() - w.t0:.1f}秒）")
w.send("preview on")
check(w.wait(lambda: w.status("P") is not None, 30) and len(w.status("P")[1]) == 800 * 450 * 4, "途中の絵が届く")
w.send("preview off"); w.send("pause"); time.sleep(1.5)
a = w.seconds(); time.sleep(3); b = w.seconds()
check(a == b, f"演奏中は止まる（{a:.2f} → {b:.2f}）")
w.send("resume")
check(w.wait(lambda: w.seconds() > b, 30), "続きから作る")
start = time.time()
w.wait(lambda: w.status("D") or w.status("F"), 600)
done = w.status("D")
check(done is not None, f"できた {done or w.status('F')}")
w.p.wait(20)
print(f"    全部で {time.time() - w.t0:.1f}秒")
after = tree()
changed = sorted(k for k in before.keys() | after.keys() if before.get(k) != after.get(k))
check(not changed, f"本体のフォルダに何も書いていない {changed[:8]}")
if done:
    path = done[1]
    info = subprocess.run([ffmpeg, "-hide_banner", "-i", path], capture_output=True, text=True, encoding="utf-8", errors="replace").stderr
    print("\n".join("    " + l.strip() for l in info.splitlines() if "Stream" in l or "Duration" in l))
    check("1920x1080" in info and "60 fps" in info and "aac" in info, "1080p60・音つき")
    raw = subprocess.run([ffmpeg, "-loglevel", "error", "-i", path, "-vf", "scale=32:18:flags=area", "-pix_fmt", "gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-"], capture_output=True).stdout
    frames = np.frombuffer(raw, np.uint8).reshape(-1, 18 * 32).astype(int)
    check(abs(len(frames) / 60 - float(done[3])) < 0.1, f"コマの数 {len(frames)}（{float(done[3]):.2f}秒）")
    flat = np.nonzero(frames.std(axis=1) <= 5)[0]   # 始まり・演奏からリザルトへ・終わりの暗転だけは、一色になる
    check(len(flat) < len(frames) * 0.1, f"一色のコマは暗転だけ（{len(flat)}コマ：{sorted({int(f) // 60 for f in flat})}秒のあたり）")
    check(frames[0].mean() < 24, f"最初のコマは真っ暗（明るさ {frames[0].mean():.0f}）")
    # 1コマだけ、前後と大きく違う（レーンや点数が一瞬消える）所が無いか
    diff = lambda a, b: np.abs(a - b).mean(axis=1)
    alone = np.minimum(diff(frames[:-2], frames[1:-1]), diff(frames[1:-1], frames[2:])) - diff(frames[:-2], frames[2:])
    check(alone.max() < 4, f"一瞬だけ欠けるコマが無い（いちばん違う所 {alone.argmax() + 1}コマ目・{alone.max():.1f}）")
    check((np.abs(np.diff(frames[60:], axis=0)).sum(axis=1) > 0).mean() > 0.3, "絵が動いている")
    pcm = np.frombuffer(subprocess.run([ffmpeg, "-loglevel", "error", "-i", path, "-ac", "1", "-ar", "48000", "-af", "bandpass=f=1000:w=60", "-f", "f32le", "-"], capture_output=True).stdout, np.float32)
    level = np.abs(pcm); on = []
    i = 0
    while i < len(level):
        j = int(np.argmax(level[i:] > level.max() * 0.4))
        if level[i + j] <= level.max() * 0.4: break
        on.append((i + j) / 48.0); i += j + 24000
    # 打音：「ピッ」（1000Hz）を消した残りに、0.5秒ごとの音符の音があるか（12/31：全部の打音が入っていなかった）
    rest = np.abs(np.frombuffer(subprocess.run([ffmpeg, "-loglevel", "error", "-i", path, "-ac", "1", "-ar", "48000", "-af", "bandreject=f=1000:w=700,bandreject=f=1000:w=700", "-f", "f32le", "-"], capture_output=True).stdout, np.float32))
    hits = [float(rest[int((on[0] + at) * 48):int((on[0] + at) * 48) + 2400].max()) for at, _ in notes if at % 1000 == 500]
    quiet = float(rest[int((on[0] - 400) * 48):int((on[0] - 100) * 48)].max())
    check(min(hits) > max(0.01, quiet * 4), f"打音が入っている {[round(h, 3) for h in hits]}（何も無い所 {quiet:.4f}）")
    gaps = np.diff(on[:7])
    check(len(gaps) >= 5 and np.abs(gaps - 1000).max() < 15, f"曲の「ピッ」が1秒ごと {[round(float(g), 1) for g in gaps]}")

# 設定を変えて：120fps・1440p・リザルトなし・曲の音量 0
start = time.time()
w = Worker("120,24,1440,0,100,0,0")
w.wait(lambda: w.status("D") or w.status("F"), 600)
second = w.status("D")
check(second is not None, f"120fps・1440p でできた（{time.time() - start:.1f}秒） {second or w.status('F')}")
w.p.wait(20)
if second:
    info = subprocess.run([ffmpeg, "-hide_banner", "-i", second[1]], capture_output=True, text=True, encoding="utf-8", errors="replace").stderr
    print("\n".join("    " + l.strip() for l in info.splitlines() if "Stream" in l or "Duration" in l))
    check("2560x1440" in info and "120 fps" in info, "2560×1440・120fps")
    check(done is None or float(second[3]) < float(done[3]) - 5, f"リザルトの分だけ短い（{second[3]}秒）")
    pcm = np.abs(np.frombuffer(subprocess.run([ffmpeg, "-loglevel", "error", "-i", second[1], "-ac", "1", "-ar", "48000", "-f", "f32le", "-"], capture_output=True).stdout, np.float32))
    levels = [float(pcm[int((3000 + at) * 48):int((3000 + at) * 48) + 2400].max()) for at, _ in notes]
    empty = float(pcm[int(2500 * 48):int(2900 * 48)].max())
    check(min(levels) > 0.05 and empty < 0.01, f"打音だけが、音符の時刻に入っている {[round(v, 2) for v in levels]}（前 {empty:.4f}）")

for how in ("やめる", "本体が落ちる"):
    w = Worker()
    w.wait(lambda: w.seconds() > 0.3, 240)
    if how == "やめる": w.send("quit")
    else:
        w.stop = True   # 読むのをやめて、入り口も出口も閉じる
        w.p.stdin.close()
        w.thread.join(5)
        w.p.stdout.close()
    try: w.p.wait(20)
    except subprocess.TimeoutExpired: pass
    check(w.p.poll() is not None and not list(videos.glob("作成中_*")), f"{how}：すぐ終わって、作りかけが残らない")
    if w.p.poll() is None: w.p.kill()
print("全部PASS" if not bad else f"FAIL {bad}個")
sys.exit(bad > 0)
