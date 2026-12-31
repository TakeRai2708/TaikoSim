# 動画の中で、曲がいつ始まったか。曲の波形と照らし合わせる（打音が先に鳴っていても、まちがえない）
#   使い方：python song_start.py 動画 曲.wav 始まるはずの秒    ずれが 15ms を超えたら失敗
import subprocess, sys
import numpy as np

RATE = 8000
def load(path):
    raw = subprocess.run(["ffmpeg", "-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", str(RATE), "-f", "f32le", "-"], capture_output=True, check=True).stdout
    return np.frombuffer(raw, np.float32).astype(np.float64)

video, song, want = load(sys.argv[1]), load(sys.argv[2]), float(sys.argv[3])
size = 1 << int(np.ceil(np.log2(len(video) + len(song))))
match = np.fft.irfft(np.fft.rfft(video, size) * np.conj(np.fft.rfft(song, size)), size)[:len(video)]
at = int(np.argmax(match)) / RATE
part = video[int(at * RATE):int(at * RATE) + len(song)]
alike = match.max() / (np.linalg.norm(part) * np.linalg.norm(song[:len(part)]) + 1e-9)
first = int(np.argmax(np.abs(video) > 10 ** (-45 / 20))) / RATE
print(f"曲の始まり {at:.4f}秒　ずれ {(at - want) * 1000:.1f}ms　似ている度 {alike:.2f}　最初に音が出た所 {first:.3f}秒（打音のこともある）")
sys.exit(int(abs(at - want) > 0.015 or alike < 0.2))
