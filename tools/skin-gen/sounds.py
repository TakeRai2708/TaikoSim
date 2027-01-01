# 効果音とBGM(すべてプログラムで合成。著作物は使っていない)
import numpy as np, subprocess, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import OUT
SR = 44100
rng = np.random.default_rng(1)

def t(sec): return np.arange(int(SR * sec)) / SR
def env(n, a=0.005, d=0.2, sustain=0.0, release=None):
    x = np.arange(n) / SR
    e = np.minimum(1, x / max(a, 1e-4)) * (sustain + (1 - sustain) * np.exp(-x / d))
    return e
def note(freq, sec, wave='tri', d=0.4, amp=0.3, a=0.005):
    x = t(sec)
    ph = 2 * np.pi * freq * x
    if wave == 'sin': y = np.sin(ph)
    elif wave == 'tri': y = 2 / np.pi * np.arcsin(np.sin(ph))
    elif wave == 'sq': y = np.sign(np.sin(ph)) * 0.5
    else: y = np.sin(ph) + 0.3 * np.sin(2 * ph) + 0.15 * np.sin(3 * ph)
    return y * env(len(x), a=a, d=d) * amp
def bell(freq, sec, amp=0.25):
    x = t(sec)
    y = (np.sin(2 * np.pi * freq * x) + 0.5 * np.sin(2 * np.pi * freq * 2.76 * x) * np.exp(-x / 0.15)
         + 0.25 * np.sin(2 * np.pi * freq * 5.4 * x) * np.exp(-x / 0.06))
    return y * np.exp(-x / 0.6) * amp
def mix(total, parts):
    out = np.zeros(int(SR * total))
    for start, sig in parts:
        i = int(SR * start); j = min(len(out), i + len(sig))
        out[i:j] += sig[:j - i]
    return out
def mtof(m): return 440 * 2 ** ((m - 69) / 12)
def rms_peak_db(y, win=0.05):
    """50ms ずつの音の大きさ(RMS)の一番大きいところ(dB)。耳で感じる大きさに近い"""
    n = max(1, int(SR * win))
    c = np.cumsum(np.concatenate([[0.0], y * y]))
    if len(y) <= n: return 10 * np.log10(max(1e-12, c[-1] / len(y)))
    return 10 * np.log10(max(1e-12, ((c[n:] - c[:-n]) / n).max()))

def loud(y, target_db, ceiling=0.89):
    """たたく音を target_db(50ms の RMS)まで大きくする。
       音量を上げるだけだと割れるので、tanh(ソフトリミッター)でてっぺんを丸める。ピークは ceiling(−1dB。ogg にすると少しはみ出すので余裕をとる)まで"""
    y = y / max(1e-6, np.abs(y).max())
    lo, hi = 1.0, 40.0
    for _ in range(40):
        g = (lo + hi) / 2
        if rms_peak_db(np.tanh(g * y) / np.tanh(g) * ceiling) < target_db: lo = g
        else: hi = g
    return np.tanh(lo * y) / np.tanh(lo) * ceiling

# 11/5 にたけらいが「シンプルの音色が小さい」。A-Style の音を同じ測り方で測ると ドン −4.0dB・カッ −8.0dB だった
DON_DB, KA_DB = -4.0, -8.0

def save(rel, y, peak=0.85):
    y = y / max(1e-6, np.abs(y).max()) * peak
    path = os.path.join(OUT, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    wav = path[:-4] + '.wav'
    import wave
    with wave.open(wav, 'w') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((y * 32767).astype(np.int16).tobytes())
    subprocess.run(['ffmpeg', '-v', 'error', '-y', '-i', wav, '-c:a', 'libvorbis', '-q:a', '5', path], check=True)
    os.remove(wav)

def don():
    x = t(0.35)
    f = 70 + 110 * np.exp(-x / 0.03)
    ph = 2 * np.pi * np.cumsum(f) / SR
    y = np.sin(ph) * np.exp(-x / 0.12)
    y += rng.normal(0, 1, len(x)) * np.exp(-x / 0.006) * 0.4
    return y
CLICK = 0.7
def don_hit():
    """打音のドン：don() に、バチが当たる「コツッ」を足す（1/2）。
       前は loud() の丸めで頭の高い音がつぶれて、1kHz より上が 0%（本物の音は約8%）。叩いた瞬間が分かりにくかった"""
    body = loud(don() * np.exp(-t(0.35) / 0.3), DON_DB)
    x = t(0.35)
    r = np.random.default_rng(20270102)
    n = np.convolve(r.normal(0, 1, len(x)), [0.25, 0.5, 0.25], 'same')
    n = n - np.convolve(n, np.ones(40) / 40, 'same')      # 約1kHz より下を抜く
    click = n / np.abs(n[:400]).max() * np.exp(-x / 0.016) + 0.6 * np.sin(2 * np.pi * 1250 * x) * np.exp(-x / 0.028)
    return np.tanh((body + click * CLICK) * 1.5)
def ka():
    x = t(0.12)
    n = rng.normal(0, 1, len(x))
    n = np.convolve(n, [1, -0.9], 'same')
    y = n * np.exp(-x / 0.012) * 0.6 + np.sin(2 * np.pi * 1900 * x) * np.exp(-x / 0.03) * 0.8 + np.sin(2 * np.pi * 3100 * x) * np.exp(-x / 0.02) * 0.4
    return y
def pop():
    x = t(0.25)
    return rng.normal(0, 1, len(x)) * np.exp(-x / 0.03) + np.sin(2 * np.pi * 600 * x * (1 + x * 3)) * np.exp(-x / 0.05) * 0.6

def arp(midis, step, sec_each, wave='tri', amp=0.3, d=0.5):
    return [(i * step, note(mtof(m), sec_each, wave, d=d, amp=amp)) for i, m in enumerate(midis)]

def fanfare(kind):
    if kind == 'fail':
        parts = arp([67, 64, 60, 55], 0.28, 1.2, 'tri', 0.3, 0.6) + [(1.2, note(mtof(48), 2.5, 'sin', d=1.2, amp=0.35))]
        return mix(4.5, parts)
    if kind == 'clear':
        parts = arp([60, 64, 67, 72], 0.12, 1.0, 'tri', 0.3) + [(0.55, sum_chord([60, 64, 67, 72], 2.8, 0.18))]
        return mix(4.5, parts)
    if kind == 'fc':
        parts = arp([60, 64, 67, 72, 76, 79], 0.1, 1.0, 'saw', 0.22) + [(0.7, sum_chord([60, 64, 67, 72, 76], 3.5, 0.15))]
        parts += [(1.2 + i * 0.25, bell(mtof(84 + (i % 3) * 3), 1.0, 0.12)) for i in range(8)]
        return mix(6.5, parts)
    parts = arp([60, 64, 67, 72, 76, 79, 84], 0.09, 1.0, 'saw', 0.22) + [(0.7, sum_chord([60, 64, 67, 71, 74, 79], 4.5, 0.15))]
    parts += [(1.0 + i * 0.18, bell(mtof(84 + (i * 5) % 12), 1.0, 0.12)) for i in range(16)]
    return mix(7.5, parts)
def sum_chord(midis, sec, amp):
    return sum(note(mtof(m), sec, 'tri', d=sec * 0.5, amp=amp, a=0.02) for m in midis)

def bgm():
    bpm = 120; beat = 60 / bpm; bars = 16; total = bars * 4 * beat
    prog = [[60, 64, 67], [57, 60, 64], [65, 69, 72], [67, 71, 74]]
    parts = []
    for bar in range(bars):
        chord = prog[bar % 4]
        t0 = bar * 4 * beat
        parts.append((t0, sum(note(mtof(m), 4 * beat, 'sin', d=2.0, amp=0.08, a=0.05) for m in chord)))
        for b in range(4):
            parts.append((t0 + b * beat, note(mtof(chord[0] - 24), beat * 0.9, 'tri', d=0.25, amp=0.25)))
            parts.append((t0 + b * beat, don()[:int(SR * 0.3)] * (0.35 if b % 2 == 0 else 0.0)))
            parts.append((t0 + b * beat + beat / 2, ka()[:int(SR * 0.1)] * 0.15))
        melody = [chord[2] + 12, chord[1] + 12, chord[0] + 12, chord[1] + 12]
        for i, m in enumerate(melody):
            parts.append((t0 + i * beat, bell(mtof(m), beat * 1.5, 0.08)))
    return mix(total, parts)

def sparkle(n_notes, tail):
    """キラリ✨：高い音が速く上がって、きらきらが残る"""
    base = [84, 88, 91, 96, 100, 103, 108]
    parts = [(i * 0.045, bell(mtof(base[i]), 0.9 + tail * 0.5, 0.22)) for i in range(n_notes)]
    # きらきら(高い音の粒が、だんだん小さくなりながら散る)
    r = np.random.default_rng(5)
    for k in range(int(10 * tail)):
        st = 0.15 + k * 0.09 + r.uniform(0, 0.04)
        m = 96 + r.integers(0, 4) * 4
        parts.append((st, bell(mtof(m), 0.5, 0.07 * (1 - k / (10 * tail + 1)))))
    # 最初の「シャッ」
    x = t(0.25)
    shh = rng.normal(0, 1, len(x)); shh = shh - np.convolve(shh, np.ones(6) / 6, 'same')
    parts.append((0, shh * np.exp(-x / 0.05) * 0.10))
    return mix(0.4 + tail + 0.6, parts)

def kyoton():
    """きょとん？：ポンと鳴って、「ん？」と少し上がって止まる"""
    x1 = t(0.18)
    f1 = 330 * np.exp(-x1 * 2.0)
    pon = np.sin(2 * np.pi * np.cumsum(f1) / SR) * np.exp(-x1 / 0.06)
    x2 = t(0.45)
    f2 = 300 + 140 * np.clip(x2 / 0.25, 0, 1) ** 1.5
    hm = np.sin(2 * np.pi * np.cumsum(f2) / SR) + 0.2 * np.sin(4 * np.pi * np.cumsum(f2) / SR)
    hm *= np.minimum(1, x2 / 0.02) * np.exp(-np.maximum(0, x2 - 0.25) / 0.06) * 0.55
    return mix(1.0, [(0, pon), (0.32, hm)])

def skip():
    """選曲画面で、カッを速くたたいて7曲まとめて飛ぶときの音(シュッ。0.2秒)"""
    x = t(0.2)
    n = np.random.default_rng(29).normal(0, 1, len(x))   # ほかの音の乱数の順番を変えないように、別の乱数を使う
    # 高い音がだんだん上がっていく「シュッ」(雑音を、上がっていく音で揺らす)
    f = 900 + 2600 * (x / 0.2) ** 1.5
    tone = np.sin(2 * np.pi * np.cumsum(f) / SR)
    y = n * tone * np.minimum(1, x / 0.03) * np.exp(-x / 0.07)
    y += np.sin(2 * np.pi * 1900 * x) * np.exp(-x / 0.025) * 0.5   # 頭にカッっぽい音
    return y

def ura_flip():
    """難易度選択で、おに ⇔ 裏おにを切り替えたときの音(キラッと上がる和音。0.7秒)"""
    return mix(0.8, [(0, don() * 0.6)] + [(0.03 + i * 0.05, bell(mtof(m), 0.7, 0.22)) for i, m in enumerate([72, 79, 84, 91])])

# 「ランダムにえらぶ」の時間割。SongSelectRandom.cs の RollFirst・RollStep・RollCount と同じにする
ROLL_FIRST, ROLL_STEP, ROLL_COUNT = 0.07, 1 / 15, 24

def random_roll():
    """「ランダムにえらぶ」で、回り始めてから曲が決まるまで続く音(約1.67秒)。
       曲が変わるたびに、木琴みたいな音がコロコロ鳴って、3つの山でだんだん高くなる。決まった瞬間のドンは本体が鳴らす"""
    scale = [0, 2, 4, 7, 9]                       # ドレミソラ(どこで止めても変に聞こえない)
    def degree(i): return 72 + 12 * (i // 5) + scale[i % 5]
    end = ROLL_FIRST + ROLL_COUNT * ROLL_STEP
    parts = []
    for i in range(ROLL_COUNT):
        run, k = divmod(i, 8)
        m = degree(run * 2 + [0, 2, 1, 3, 2, 4, 3, 5][k])
        x = t(0.22)
        f = mtof(m)
        y = np.sin(2 * np.pi * f * x) * np.exp(-x / 0.055) + 0.35 * np.sin(2 * np.pi * f * 3.93 * x) * np.exp(-x / 0.012)
        y *= np.minimum(1, x / 0.0015)
        parts.append((ROLL_FIRST + i * ROLL_STEP, y * (0.45 + 0.55 * i / (ROLL_COUNT - 1))))
    # 後ろで、だんだん大きくなる「シャラーッ」
    x = t(end)
    n = np.random.default_rng(1224).normal(0, 1, len(x))
    n = n - np.convolve(n, np.ones(5) / 5, 'same')
    parts.append((0, n * (x / end) ** 2 * 0.07))
    y = mix(end + 0.06, parts)
    fade = int(SR * 0.06)                         # ドンの頭にかぶらないように、決まった所で消える
    y[-fade:] *= np.linspace(1, 0, fade)
    return y

def random_stop():
    """シンプル用の、曲が決まった瞬間の音(本体のドンに重ねる)。木琴とベルの和音"""
    return mix(1.0, [(i * 0.012, bell(mtof(m), 0.95, 0.2)) for i, m in enumerate([72, 79, 84, 88])])

def roll_parts(make):
    """曲が変わるたびに make(何曲目, 0→1) の音を鳴らす"""
    return [(ROLL_FIRST + i * ROLL_STEP, make(i, i / (ROLL_COUNT - 1))) for i in range(ROLL_COUNT)]

def finish_roll(parts):
    end = ROLL_FIRST + ROLL_COUNT * ROLL_STEP
    y = mix(end + 0.06, parts)
    fade = int(SR * 0.06)
    y[-fade:] *= np.linspace(1, 0, fade)
    return y

def random_roll_matsuri():
    """A-Style 用(お祭り)：高い木・低い木が交互に「カラコロ」鳴って、後ろで太鼓の「ドロドロドロ…」と鈴がだんだん大きくなる"""
    end = ROLL_FIRST + ROLL_COUNT * ROLL_STEP
    parts = roll_parts(lambda i, p: woodblock([880, 660, 990, 740][i % 4] * (1 + 0.18 * p)) * (0.5 + 0.35 * p))
    r = np.random.default_rng(311)
    at, k = 0.0, 0
    while at < end - 0.02:                         # 太鼓のロール(だんだん細かく)
        p = at / end
        x = t(0.12)
        f = (95 + 25 * (k % 2)) + 50 * np.exp(-x / 0.012)
        parts.append((at, np.sin(2 * np.pi * np.cumsum(f) / SR) * np.exp(-x / 0.045) * (0.12 + 0.6 * p ** 1.5)))
        at += 0.075 - 0.035 * p; k += 1
    x = t(end)                                     # 鈴の「シャンシャン」
    suzu = sum(np.sin(2 * np.pi * f * x + r.uniform(0, 6)) for f in (5230, 6170, 7040, 8210)) / 4
    suzu *= (0.5 + 0.5 * np.cos(2 * np.pi * (x - ROLL_FIRST) / (ROLL_STEP * 2))) ** 3
    parts.append((0, suzu * (x / end) ** 1.5 * 0.16))
    return finish_roll(parts)

def random_stop_matsuri():
    """A-Style 用の、決まった瞬間：拍子木の「カン！」と、和風の音階(レ・ソ・ラ・レ)の鐘"""
    x = t(0.3)
    ki = (np.sin(2 * np.pi * 1480 * x) + 0.6 * np.sin(2 * np.pi * 2310 * x) + 0.3 * np.sin(2 * np.pi * 3890 * x)) * np.exp(-x / 0.035)
    return mix(1.1, [(0, ki * 0.4)] + [(0.01 + i * 0.018, bell(mtof(m), 1.05, 0.17)) for i, m in enumerate([74, 79, 81, 86])])

def random_roll_neon():
    """R-Style 用(きらきらした電子音)：2オクターブを上がったり下がったりしながら、だんだん明るくなる"""
    end = ROLL_FIRST + ROLL_COUNT * ROLL_STEP
    chord = [57, 64, 69, 71, 73, 76]               # ラ・ミ・ラ・シ・ド♯・ミ
    shape = [0, 2, 4, 5, 3, 1]
    def make(i, p):
        f = mtof(chord[shape[i % 6]] + 12 * (i // 12) + 12)
        x = t(0.2)
        y = sum(np.sin(2 * np.pi * f * h * x) / h * (0.25 + 0.75 * p) ** (h - 1) for h in range(1, 7) if f * h < 16000)
        y *= np.minimum(1, x / 0.002) * np.exp(-x / 0.06)
        return (y + 0.35 * np.concatenate([np.zeros(int(SR * 0.033)), y])[:len(y)]) * (0.4 + 0.45 * p)
    x = t(end)                                     # 後ろで音が上がっていく
    f = 220 * 4 ** (x / end)
    rise = np.sin(2 * np.pi * np.cumsum(f) / SR) + 0.5 * np.sin(2 * np.pi * np.cumsum(f * 1.006) / SR)
    return finish_roll(roll_parts(make) + [(0, rise * (x / end) ** 2 * 0.16)])

def random_stop_neon():
    """R-Style 用の、決まった瞬間：明るい和音が一気に開いて、きらきらが残る"""
    parts = [(0, note(mtof(m), 0.9, 'saw', d=0.28, amp=0.13)) for m in [57, 69, 73, 76, 81]]
    parts += [(0.03 + i * 0.045, bell(mtof(m), 0.7, 0.09)) for i, m in enumerate([93, 97, 100, 105])]
    return mix(1.1, parts)

# A-Style・R-Style に足りない音(ゲーム本体の Assets/SkinSounds/<スキンの名前>/。元のスキンの音は使っていない)
SKIN_SOUNDS = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'TakeTaikoSimulator', 'Assets', 'SkinSounds'))

def random_sounds():
    global OUT
    save('Sound/SongSelect/RandomRoll.ogg', random_roll(), peak=0.6)
    save('Sound/SongSelect/RandomStop.ogg', random_stop(), peak=0.45)
    old = OUT
    try:
        for name, roll, stop in (('A-Style', random_roll_matsuri(), random_stop_matsuri()), ('R-Style', random_roll_neon(), random_stop_neon())):
            OUT = os.path.join(SKIN_SOUNDS, name)
            save('Sound/SongSelect/RandomRoll.ogg', roll, peak=0.6)
            save('Sound/SongSelect/RandomStop.ogg', stop, peak=0.45)
    finally:
        OUT = old

# ===== 音色(exe の横の HitSounds/。スキンとは別。TakeTaikoSimulator/HitSounds/ に作る) =====
HITSOUNDS = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'TakeTaikoSimulator', 'HitSounds'))

def save_hitsound(folder, name, don_sig, ka_sig):
    """音色1つ(dong.ogg・ka.ogg・HitSounds.json)。OpenTaiko の Global/HitSounds と同じ並び"""
    import json
    d = os.path.join(HITSOUNDS, folder)
    os.makedirs(d, exist_ok=True)
    global OUT
    old = OUT
    try:
        OUT = d
        save('dong.ogg', loud(don_sig, DON_DB), peak=0.89)
        save('ka.ogg', loud(ka_sig, KA_DB), peak=0.89)
    finally:
        OUT = old
    with open(os.path.join(d, 'HitSounds.json'), 'w', encoding='utf-8') as f:
        json.dump({'name': name}, f, ensure_ascii=False, indent=2)

def electro_don():
    """電子音のドン(低いサイン波がすっと下がる)"""
    x = t(0.3)
    f = 60 + 160 * np.exp(-x / 0.02)
    return np.sin(2 * np.pi * np.cumsum(f) / SR) * np.exp(-x / 0.09) + np.sign(np.sin(2 * np.pi * 110 * x)) * np.exp(-x / 0.01) * 0.2

def electro_ka():
    """電子音のカッ(高い四角い波の短い音)"""
    x = t(0.12)
    return np.sign(np.sin(2 * np.pi * 1760 * x)) * np.exp(-x / 0.025) * 0.5 + np.sin(2 * np.pi * 2640 * x) * np.exp(-x / 0.015) * 0.4

def clap(bright):
    """手拍子(雑音を何回か重ねる)。bright が大きいほど高い音"""
    r = np.random.default_rng(int(bright * 10))
    x = t(0.25)
    n = r.normal(0, 1, len(x))
    n = np.convolve(n, [1, -bright], 'same')
    e = np.zeros(len(x))
    for k, delay in enumerate((0, 0.009, 0.018)):
        i = int(delay * SR)
        e[i:] += np.exp(-(x[: len(x) - i]) / (0.008 if k < 2 else 0.06))
    return n * e

def woodblock(freq):
    """ウッドブロック(木をたたいたような、こもった短い音)"""
    x = t(0.18)
    return (np.sin(2 * np.pi * freq * x) + 0.4 * np.sin(2 * np.pi * freq * 2.7 * x)) * np.exp(-x / 0.035) + \
        np.random.default_rng(int(freq)).normal(0, 1, len(x)) * np.exp(-x / 0.003) * 0.3

def save_taiko():
    """スキンのドン・カッ(Sound/Taiko/0.Taiko/)"""
    save('Sound/Taiko/0.Taiko/don.ogg', don_hit(), peak=0.89)
    save('Sound/Taiko/0.Taiko/ka.ogg', loud(ka(), KA_DB), peak=0.89)

def hitsounds():
    save_hitsound('Electro', '電子音', electro_don(), electro_ka())
    save_hitsound('Clap', '手拍子', clap(0.2), clap(0.9))
    save_hitsound('WoodBlock', 'ウッドブロック', woodblock(520), woodblock(1150))

def run():
    save_taiko()
    save('Sound/Taiko/Balloon.ogg', pop())
    save('Sound/EnsoGame/End/Failed.ogg', kyoton())
    save('Sound/EnsoGame/End/Clear.ogg', sparkle(3, 1.0))
    save('Sound/EnsoGame/End/FullCombo.ogg', sparkle(5, 1.3))
    save('Sound/EnsoGame/End/DondaFullCombo.ogg', sparkle(7, 1.6))
    save('Sound/Result/ScoreDon.ogg', mix(1.0, [(0, don() * 0.8), (0.02, bell(mtof(84), 0.9, 0.2))]))
    save('Sound/Result/ScoreRank.ogg', mix(1.2, [(0, bell(mtof(79), 1.1, 0.25)), (0.08, bell(mtof(84), 1.1, 0.25))]))
    save('Sound/Result/Crown_Clear.ogg', mix(1.5, [(i * 0.07, bell(mtof(m), 1.2, 0.2)) for i, m in enumerate([72, 76, 79])]))
    save('Sound/Result/Crown_FullCombo.ogg', mix(1.8, [(i * 0.07, bell(mtof(m), 1.4, 0.2)) for i, m in enumerate([72, 76, 79, 84])]))
    save('Sound/Result/Crown_DondaFullCombo.ogg', mix(2.2, [(i * 0.06, bell(mtof(m), 1.6, 0.2)) for i, m in enumerate([72, 76, 79, 84, 88, 91])]))
    save('Sound/SongSelect/Skip.ogg', skip())
    save('Sound/SongSelect/UraFlip.ogg', ura_flip())
    random_sounds()
    hitsounds()
    # 吹き出しの音とリザルトの BGM は無し

if __name__ == '__main__':
    run()
