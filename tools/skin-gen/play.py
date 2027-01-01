# 演奏画面の画像
import sys, os, math, random
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import *
import numpy as np

E = 'Image/04.EnsoGame/'
NC = (97.5, 95.5)  # 音符・判定枠の画像の中心(A-Style と同じ。判定の位置と合う)
JF = NC            # 判定枠：音符と同じ中心。本体は判定の瞬間、音符の画像と枠の画像を同じ左上に重ねる(11/11)

# 1/2 たけらい「シンプルスキンの演奏画面だと…精度とりずらい」：本物のスキンは 黒 53・白 50・色 約41（大は 78.5）で、判定枠の真ん中に半径 39 の丸がある。
#   前は白い縁が 4px・判定枠は細い線だけで、どこで重なったか分かりにくかった
SMALL, BIG, RIM_IN = 52.5, 78.5, 12   # .5 にすると、縮めたあとの中心がちょうど NC になる

def note_disc(c, cx, cy, r, color, dark):
    # 平らな丸：外に細い黒、白い縁、中は1色。白い縁は判定枠の内側の輪と、中の色は判定枠の真ん中の丸と、同じ大きさ（ぴったり重なる瞬間が分かる）
    c.circle(cx, cy, r, fill=INK)
    c.circle(cx, cy, r - 3, fill=RIM)
    c.circle(cx, cy, r - RIM_IN, fill=color)

# 風船の形。A-Style の Notes/Normal/0/10.png を 1px ずつ測った「まんなかから上下の高さ」
#   頭の丸(半径52) → 首の帯(平ら、高さ24) → くびれ(高さ20) → ふくらみ(最大42) → 先は丸い
#   x=140 側は頭の丸のうしろに隠れる。顔(目・口)は描かない
BALLOON_X = [140, 167, 171, 184, 190, 196, 202, 208, 214, 220, 226, 232, 238, 244,
             256, 262, 268, 274, 280, 286, 292, 295, 297]
BALLOON_H = [ 24,  24,  20,  20,  22,  24,  27,  29,  32,  35,  37,39.5,  41,  42,
              42,  40,  39,  36,  32,  27,  19,  12,   0]
BALLOON_BODY = (240, 96, 28)   # ふくらみ。頭(BALLOON)より少し濃いオレンジ
BALLOON_NECK = (146, 164.5)    # 首の帯の左右。右はしに細い黒を入れてふくらみと分ける

def balloon_body(c, cy, outline=4):
    """頭の丸のうしろから右へ伸びる風船。顔(目・口)は描かない"""
    xs = np.arange(BALLOON_X[0], BALLOON_X[-1] + 0.5, 0.5)
    hs = np.interp(xs, BALLOON_X, BALLOON_H)

    def shape(shrink, fill):
        # 内側は上下に shrink 縮めつつ、先っぽも shrink 手前で閉じる(先だけ輪郭が細くならないように)
        x0, x1 = BALLOON_X[0], BALLOON_X[-1]
        scale = (x1 - shrink - x0) / (x1 - x0)
        pts = [(x0 + (x - x0) * scale, max(0.0, h - shrink)) for x, h in zip(xs, hs)]
        c.poly([(x, cy - h) for x, h in pts] + [(x, cy + h) for x, h in reversed(pts)], fill=fill)

    shape(0, INK)
    shape(outline, BALLOON_BODY)
    # 首の帯は頭と同じ明るいオレンジ
    n0, n1 = BALLOON_NECK
    half = BALLOON_H[0] - outline
    c.rect(n0, cy - half, n1 - 2, cy + half, fill=BALLOON)
    c.rect(n1 - 2, cy - BALLOON_H[0], n1, cy + BALLOON_H[0], fill=INK)

def notes():
    for folder in ('0', '1'):
        d = E + 'Notes/Normal/' + folder + '/'
        for i, (color, dark, r) in enumerate([(DON, DON_DARK, SMALL), (KA, KA_DARK, SMALL), (DON, DON_DARK, BIG), (KA, KA_DARK, BIG)]):
            c = Canvas(195, 195); note_disc(c, *NC, r, color, dark)
            c.save(d + f'{i}.png')
        for head, body, end, r in [(4, 5, 6, SMALL), (7, 8, 9, BIG)]:
            c = Canvas(195, 195); note_disc(c, *NC, r, ROLL, ROLL_DARK); c.save(d + f'{head}.png')
            c = Canvas(195, 195)
            c.rect(-2, NC[1] - r, 197, NC[1] + r, fill=INK)
            c.rect(-2, NC[1] - r + 3, 197, NC[1] + r - 3, fill=RIM)
            c.rect(-2, NC[1] - r + RIM_IN, 197, NC[1] + r - RIM_IN, fill=ROLL)
            c.save(d + f'{body}.png')
            c = Canvas(195, 195)
            c.d.pieslice([c.s(-r), c.s(NC[1] - r), c.s(r), c.s(NC[1] + r)], -90, 90, fill=INK)
            c.d.pieslice([c.s(-r + 3), c.s(NC[1] - r + 3), c.s(r - 3), c.s(NC[1] + r - 3)], -90, 90, fill=RIM)
            c.d.pieslice([c.s(-r + RIM_IN), c.s(NC[1] - r + RIM_IN), c.s(r - RIM_IN), c.s(NC[1] + r - RIM_IN)], -90, 90, fill=ROLL)
            c.rect(-2, NC[1] - r + RIM_IN, 1, NC[1] + r - RIM_IN, fill=ROLL)
            c.save(d + f'{end}.png')
        # 風船：A-Style と同じ形(首でくびれて、ふくらんで、先は丸い)。顔は描かない
        c = Canvas(390, 195)
        balloon_body(c, NC[1])
        note_disc(c, *NC, SMALL, BALLOON, (190, 80, 20))
        c.save(d + '10.png')

def judge_frame():
    c = Canvas(195, 195)
    c.circle(*JF, 79.5, outline=(112, 112, 122, 200), width=5)     # 大音符の外側
    c.circle(*JF, 53.5, outline=(176, 176, 188, 215), width=6)     # 小音符の白い縁
    c.circle(*JF, 40.5, fill=(84, 84, 94, 205))                    # 小音符の中の色
    c.save(E + 'Notes/JudgementFrame.png')

def se_notes():
    words = ['ドン', 'ド', 'コ', 'カ', 'カッ', 'ドン(大)', 'カッ(大)', '連打', 'っ!!', 'ふうせん', 'くすだま']
    c = Canvas(130, 440)
    for i, w in enumerate(words):
        size = 27 if len(w) <= 3 else 22
        c.text(65, i * 40 + 20, w, size, (255, 255, 255), stroke=3, stroke_fill=INK)
    c.save(E + 'SENotes.png')
    im = Image.new('RGBA', (1, 40), (0, 0, 0, 0))
    for y, col in [(13, (110, 110, 118, 255)), (14, (255, 255, 255, 255)), (15, (255, 255, 255, 255)), (16, (255, 255, 255, 255)),
                   (17, (255, 255, 255, 255)), (18, (255, 255, 255, 255)), (19, (255, 255, 255, 255)), (20, (255, 255, 255, 255)),
                   (21, (255, 255, 255, 255)), (22, (255, 255, 255, 255)), (23, (110, 110, 118, 255)), (24, (40, 40, 44, 230))]:
        im.putpixel((0, y), col)
    save_image(im, E + 'SENotes_Rolling.png')

def lanes():
    c = Canvas(1426, 264)
    c.rect(0, 0, 1426, 264, fill=(0, 0, 0))
    c.rect(0, 12, 1426, 206.6, fill=LANE)
    c.rect(0, 213, 1426, 251.6, fill=(112, 112, 122))
    c.save(E + 'Lane/Background_1P.png')
    def gradient(rel, color, a0, a1, color2=None):
        w, h = 1426, 219
        x = np.arange(w) / w
        alpha = np.clip(a0 + (a1 - a0) * x, 0, 255)
        arr = np.zeros((h, w, 4), np.uint8)
        col = np.array(color, float)[None, :] * (1 - x[:, None]) + np.array(color2 or color, float)[None, :] * x[:, None]
        arr[12:207, :, :3] = col.astype(np.uint8)[None, :, :]
        arr[12:207, :, 3] = alpha.astype(np.uint8)[None, :]
        save_image(Image.fromarray(arr, 'RGBA'), rel)
    gradient(E + 'Lane/Red.png', (255, 40, 30), 255, 40)
    gradient(E + 'Lane/Blue.png', (40, 170, 255), 255, 40)
    gradient(E + 'Lane/Yellow.png', (255, 220, 40), 255, 40)
    gradient(E + 'Lane/GoGo.png', (110, 20, 60), 248, 248, (220, 80, 150))
    gradient(E + 'Lane/Branch_Normal.png', (40, 40, 44), 0, 0)
    gradient(E + 'Lane/Branch_Expert.png', (40, 130, 200), 253, 253)
    gradient(E + 'Lane/Branch_Master.png', (200, 50, 175), 253, 253)
    for name, txt, col in [('Normal', '普通譜面', (235, 235, 240)), ('Expert', '玄人譜面', (140, 220, 255)), ('Master', '達人譜面', (255, 160, 230))]:
        c = Canvas(1426, 195)
        c.text(1249.5, 95, txt, 62, col + (220,), stroke=4, stroke_fill=(20, 20, 26, 200))
        c.save(E + f'Lane/Branch_{name}_Text.png')

def panel():
    c = Canvas(499, 264)
    c.rect(0, 0, 499, 264, fill=(0, 0, 0))
    for y in range(12, 252):
        t = (y - 12) / 240
        c.rect(0, y, 499, y + 1, fill=lerp((150, 38, 48), (96, 24, 36), t))
    c.rect(0, 252, 499, 264, fill=(0, 0, 0))
    c.save(E + 'MiniTaiko/Background_1P.png')
    c = Canvas(499, 264)
    c.rect(0, 8, 303, 63, fill=(0, 0, 0, 127), radius=12)
    c.save(E + 'MiniTaiko/Background_Score.png')

def mini_taiko():
    """ミニ太鼓(縦に5コマ：太鼓・右面・左面・右縁・左縁)。平らな塗りに、革のふち・鋲・胴の陰を足したもの"""
    W, H = 180, 200
    yy, xx = np.mgrid[0:H * SS, 0:W * SS].astype(float)
    xx, yy = (xx + 0.5) / SS, (yy + 0.5) / SS
    CX = 89.5
    HEAD, FACE = (78, 73.5, 66), (75.5, 57, 49)   # 革ぜんたい・打つ面の (中心のy, 横半径, 縦半径)

    def oval(cy, rx, ry, grow=0.0):
        return ((xx - CX) / (rx + grow)) ** 2 + ((yy - cy) / (ry + grow)) ** 2 <= 1

    def down(cy, rx, ry, drop, grow=0.0):
        """だ円を下へ drop だけのばした形(筒)"""
        return oval(cy, rx, ry, grow) | oval(cy + drop, rx, ry, grow) | ((np.abs(xx - CX) <= rx + grow) & (yy >= cy) & (yy <= cy + drop))

    class Layer:
        def __init__(self):
            self.a = np.zeros((H * SS, W * SS, 4))   # 色は乗算済み
        def fill(self, mask, color, alpha=1.0):
            k = (mask * alpha)[..., None]
            c = np.asarray(color, float)
            c = np.broadcast_to(c, (H * SS, W * SS, 3)) if c.ndim == 1 else c
            self.a = np.concatenate([c * k, np.broadcast_to(k * 255.0, k.shape)], 2) + self.a * (1 - k)
        def image(self):
            b = self.a.reshape(H, SS, W, SS, 4).mean((1, 3))
            rgb = b[..., :3] / np.maximum(b[..., 3:] / 255.0, 1e-6)
            return np.concatenate([rgb, b[..., 3:]], 2).clip(0, 255).round().astype(np.uint8)

    def mix(c0, c1, t):
        t = np.clip(t, 0, 1)[..., None]
        return np.asarray(c0, float) * (1 - t) + np.asarray(c1, float) * t

    side = np.clip(np.abs(xx - CX) / 76, 0, 1)      # まん中 0 → はし 1
    drum = Layer()
    # 胴：はしへ行くほど濃い。パネルの赤に溶けないように、明るいオレンジ＋黒い輪郭
    #   胴・帯・革の横はばをそろえて、横の輪郭を1本のまっすぐな線にする
    body = (HEAD[0], HEAD[1], HEAD[2], 46)
    drum.fill(down(*body, 5), INK)
    drum.fill(down(*body), mix((255, 166, 62), (206, 92, 28), side ** 2.2))
    # 革の下がり(胴にかぶさる帯)と鋲
    band = down(*HEAD, 17)
    drum.fill(down(*HEAD, 21), INK)
    drum.fill(band, mix((214, 172, 116), (160, 112, 68), side ** 2))
    def tacks(layer, dark, shine):
        for deg in range(20, 161, 14):
            t = math.radians(deg)
            x, y = CX + math.cos(t) * (HEAD[1] - 2), HEAD[0] + 9.5 + math.sin(t) * HEAD[2]
            layer.fill(((xx - x) ** 2 + (yy - y) ** 2 <= 3.3 ** 2) & band, dark)
            layer.fill(((xx - x + 0.9) ** 2 + (yy - y + 1.0) ** 2 <= 1.2 ** 2) & band, shine)
    tacks(drum, (92, 52, 30), (236, 196, 140))
    # 革：黒い輪郭 → ふち → 面
    drum.fill(oval(*HEAD, 1.6), (126, 84, 50))
    drum.fill(oval(*HEAD), mix((244, 222, 180), (222, 186, 132), (yy - 12) / 132))
    drum.fill(oval(*HEAD, -2.2) & ~oval(*HEAD, -4.4), (255, 244, 216), 0.75)   # ふちの内側の明るい線
    drum.fill(oval(*FACE, 2.2), (176, 130, 82))
    edge = np.sqrt(((xx - CX) / FACE[1]) ** 2 + ((yy - FACE[0]) / FACE[2]) ** 2)
    drum.fill(oval(*FACE), mix((252, 246, 230), (238, 224, 196), (edge - 0.55) / 0.45))
    drum.fill(oval(*FACE, -3) & (np.abs(xx - 90) < 1), (196, 176, 148))

    # 1・2：ドン(面)、3・4：カッ(革のふちと、その下の鋲の帯まで。黒い輪郭にはかぶせない)
    #   丸ごと描いて、縮めたあとでまん中（x=90）から分ける。半分ずつ描くと、境目の1列が左右で重なって、両方光ると線が見える
    light = lambda c, k: tuple(v + (255 - v) * k for v in c)
    don, ka = Layer(), Layer()
    don.fill(oval(*FACE, 2.2), light(DON, 0.45))
    don.fill(oval(*FACE), mix(light(DON, 0.07), DON, (edge - 0.3) / 0.7))
    ring = oval(*HEAD, 1.6) & ~oval(*FACE, 2.2)
    ka.fill(band, mix(tuple(v * 0.88 for v in KA), tuple(v * 0.66 for v in KA), side ** 2))   # 帯は一段暗くして、ふちとの段差を残す
    tacks(ka, tuple(v * 0.5 for v in KA), light(KA, 0.35))
    ka.fill(oval(*HEAD, 1.6), tuple(v * 0.62 for v in KA))
    ka.fill(ring, light(KA, 0.45))
    ka.fill(oval(*HEAD, -0.8) & ~oval(*FACE, 4.4), KA)
    ka.a[oval(*FACE, 2.2)] = 0

    a = np.zeros((H * 5, W, 4), np.uint8)
    a[:H] = drum.image()
    for row, layer, right, alpha in [(1, don, True, 230), (2, don, False, 230), (3, ka, True, 235), (4, ka, False, 235)]:
        f = layer.image()
        f[..., 3] = (f[..., 3].astype(float) * alpha / 255).round()
        f[:, :90] *= not right   # 右の絵は左半分を、左の絵は右半分を消す
        f[:, 90:] *= right
        a[row * H:(row + 1) * H] = f
    save_image(Image.fromarray(a, 'RGBA'), E + 'MiniTaiko/MiniTaiko.png')

def numbers():
    fit_digits(E + 'MiniTaiko/Combo_Number.png', 66, 78, [((255, 255, 255), INK, 5), ((210, 220, 235), INK, 5), ((255, 205, 80), INK, 5)], 84)
    c = Canvas(134, 47); c.text(60, 28, 'コンボ', 28, (255, 255, 255), stroke=4); c.save(E + 'MiniTaiko/Combo_MiniText.png')
    fit_digits(E + 'MiniTaiko/Score.png', 39, 50, [((255, 255, 255), INK, 3), ((255, 150, 60), INK, 3), ((110, 220, 240), INK, 3)], 52)
    fit_digits(E + 'Popup/Roll_Number.png', 90, 108, [((255, 255, 255), INK, 6)], 118)
    fit_digits(E + 'Popup/Balloon_Number.png', 72, 86, [((255, 255, 255), INK, 5)], 94)
    fit_digits(E + 'Scoreboard/Number.png', 20, 23, [((255, 255, 255), INK, 2)], 25, margin=1, bottom=1)

def course_symbols():
    items = [('かんたん', (240, 120, 60)), ('ふつう', (110, 190, 80)), ('むずかしい', (90, 150, 200)), ('おに', (200, 60, 150)), ('おに裏', (130, 70, 200))]
    c = Canvas(133, 450)
    for i, (name, col) in enumerate(items):
        y = i * 90
        c.circle(66.5, y + 36, 26, fill=col)
        c.text(66.5, y + 76, name, 17 if len(name) < 5 else 14, (255, 255, 255), stroke=3)
    c.save(E + 'MiniTaiko/CourseSymbol.png')

def judge_text():
    c = Canvas(150, 450)
    c.text(75, 76, '良', 66, (255, 200, 40), stroke=5)
    c.text(75, 226, '可', 66, (255, 255, 255), stroke=5)
    c.text(74, 376, '不可', 58, (110, 140, 255), stroke=5)
    c.save(E + 'Judge.png')

def hit_effects():
    c = Canvas(810, 195)
    for cx, cy, r, col in [(100.5, 96.5, 62, (255, 214, 60)), (295.5, 96.5, 62, (235, 235, 240)), (490, 95, 88, (255, 214, 60)), (685, 95, 86, (235, 235, 240))]:
        c.circle(cx, cy, r, outline=col + (255,), width=5)
        c.circle(cx, cy, r - 8, fill=col + (60,))
    im = glow(c.image(), 4)
    save_image(im, E + 'Effects/Hit_Effects.png')

def hit_explosion():
    W = 390
    c = Canvas(W * 5, W * 4, (0, 0, 0, 255))
    for row in range(4):
        good = row in (0, 2); big = row >= 2
        for f in range(5):
            cx, cy = f * W + W / 2, row * W + W / 2 - 2
            t = f / 4
            R = (100 if not big else 122) + 40 * t
            k = 1 - t * 0.75
            base = (255, 210, 70) if good else (160, 175, 185)
            col = tuple(int(v * k) for v in base)
            c.circle(cx, cy, R, outline=col, width=(7 if big else 6) * (1 - t * 0.5))
    c.save(E + 'Effects/Hit_Explosion.png')
    c = Canvas(390, 780)
    for row, col in [(0, (255, 235, 70)), (1, (150, 170, 180))]:
        cx, cy = 195, row * 390 + 193
        c.circle(cx, cy, 150, outline=col, width=5)
    c.save(E + 'Effects/Hit_Explosion_Big.png')
    c = Canvas(390, 195)
    c.circle(97.5, 95.5, SMALL, fill=(255, 255, 255)); c.circle(292.5, 95.5, 78.5, fill=(255, 255, 255))
    c.save(E + 'Effects/Note_Flush.png')

def soul_explosion():
    c = Canvas(448, 224)
    for tile, n, R, r in [(0, 8, 56, 18), (1, 12, 89, 21)]:
        cx = tile * 224 + 111.5
        for k in range(n):
            a = -math.pi / 2 + 2 * math.pi * k / n
            c.circle(cx + math.cos(a) * R, 111.5 + math.sin(a) * R, r, fill=(250, 250, 250))
    c.save(E + 'Effects/Soul_Explosion.png')

def fireworks():
    rnd = random.Random(7)
    parts = [(rnd.uniform(0, 2 * math.pi), rnd.uniform(0.3, 1.0), rnd.choice([(255, 220, 120), (255, 255, 255)])) for _ in range(24)]
    c = Canvas(256 * 13, 256, (0, 0, 0, 255))
    for f in range(13):
        t = (f + 1) / 13
        for a, sp, col in parts:
            d = 115 * sp * (1 - (1 - t) ** 2)
            x, y = f * 256 + 128 + math.cos(a) * d, 128 + math.sin(a) * d + 12 * t * t
            k = max(0.0, 1 - t * 0.9)
            c.circle(x, y, 3.2 * (1 - t * 0.5), fill=tuple(int(v * k) for v in col))
    c.save(E + 'Effects/FireWorks.png')

def gogo_splash():
    rnd = random.Random(11)
    W, H = 280, 544
    c = Canvas(W * 10, H * 3, (0, 0, 0, 255))
    parts = [(rnd.gauss(0, 18), rnd.uniform(0.4, 1.0), rnd.uniform(-1, 1)) for _ in range(50)]
    for i in range(30):
        col, row = i % 10, i // 10
        t = i / 29
        for dx, sp, sway in parts:
            h = 470 * sp * min(1, t * 2.2)
            y = row * H + H - 10 - h + max(0, t - 0.5) * 120 * sp
            x = col * W + W / 2 + dx * (1 + t * 2.5) + sway * 30 * t
            k = max(0.0, 1 - max(0, t - 0.45) * 1.8)
            c.circle(x, y, 2.6, fill=(int(255 * k), int(235 * k), int(170 * k)))
    c.save(E + 'Effects/GoGoSplash.png')

def recolor_mask(src, rel, colorfn):
    """A-Style の画像からは「形(どこが不透明か)」だけを使って、色はこっちで塗る。
       ゲージの棒のような、位置の計算がプログラムと結び付いている画像だけに使う"""
    a = np.array(Image.open(src).convert('RGBA')).astype(float)
    out = colorfn(a)
    save_image(Image.fromarray(np.clip(out, 0, 255).astype(np.uint8), 'RGBA'), rel)

# ゲージの棒だけは、A-Style(TaikøNauts のスキン)の画像の「形」を使って色を塗り直す(位置の計算をプログラムと合わせるため)
#   A-Style の 04.EnsoGame フォルダの場所を環境変数 TAIKOSIM_ASTYLE_ENSO で渡す。無ければゲージは作らない(今の画像のまま)
AS = os.environ.get('TAIKOSIM_ASTYLE_ENSO', '').rstrip('/\\') + '/'

def gauge():
    if not os.environ.get('TAIKOSIM_ASTYLE_ENSO') or not os.path.isdir(AS):
        print('[gauge] A-Style の場所(TAIKOSIM_ASTYLE_ENSO)が無いので、ゲージは作りません')
        return
    def base(a):
        out = a.copy()
        rgb = a[:, :, :3]; al = a[:, :, 3]
        lum = rgb.mean(axis=2)
        red = (rgb[:, :, 0] > 60) & (rgb[:, :, 1] < 40)          # 1P のノルマ前
        teal = (rgb[:, :, 1] > 50) & (rgb[:, :, 0] < 60)         # 2P のノルマ前
        olive = (rgb[:, :, 0] > 60) & (rgb[:, :, 1] > 40) & (rgb[:, :, 2] < 40)  # ノルマ後
        out[:, :, :3] = 22
        out[red] = [90, 26, 40, 0]; out[teal] = [24, 70, 84, 0]; out[olive] = [96, 80, 28, 0]
        out[:, :, 3] = al
        return out
    recolor_mask(AS + 'Gauge/Gauge_Base.png', E + 'Gauge/Gauge_Base.png', base)
    def light(a):
        out = a.copy(); rgb = a[:, :, :3]
        r = (rgb[:, :, 0] > 150) & (rgb[:, :, 1] < 120)
        cy = (rgb[:, :, 2] > 150) & (rgb[:, :, 0] < 120)
        y = (rgb[:, :, 0] > 150) & (rgb[:, :, 1] > 150)
        out[r, :3] = [250, 70, 60]; out[cy, :3] = [70, 200, 240]; out[y, :3] = [255, 214, 60]
        return out
    recolor_mask(AS + 'Gauge/Gauge_Light.png', E + 'Gauge/Gauge_Light.png', light)
    recolor_mask(AS + 'Gauge/Gauge_Light_Glow.png', E + 'Gauge/Gauge_Light_Glow.png', light)
    def rainbow(a):
        out = a.copy(); h, w = a.shape[:2]
        fh = h / 24
        ys, xs = np.mgrid[0:h, 0:w]
        frame = (ys // fh) % 8
        hue = (xs / w * 0.9 + frame / 8.0) % 1.0
        import colorsys
        lut = np.array([colorsys.hsv_to_rgb(i / 256, 0.55, 1.0) for i in range(256)]) * 255
        col = lut[(hue * 255).astype(int)]
        dark = a[:, :, :3].mean(axis=2) < 40
        # A-Style の虹は、マスの下のふち（1コマの72行目）に暗い影がところどころある。
        # それを黒い帯とまちがえて塗ると、マスの下にギザギザが出る（11/5 たけらいの動画）。
        # 72行目は「1つ上も暗いとき」だけ黒にする（上が色なら上の色につなげる）
        for f in range(24):
            y = int(round(f * fh)) + 72
            if 0 < y < h:
                dark[y] &= dark[y - 1]
        out[:, :, :3] = col
        out[dark, :3] = 22
        return out
    recolor_mask(AS + 'Gauge/Rainbow.png', E + 'Gauge/Rainbow.png', rainbow)
    # 魂(8コマ)：光る玉のまわりを小さな星が回る
    c = Canvas(212 * 8, 224)
    for f in range(8):
        cx, cy = f * 212 + 100, 140
        col = [(255, 140, 60), (255, 200, 60), (170, 200, 255), (255, 140, 60), (255, 150, 220), (255, 140, 60), (255, 200, 60), (255, 140, 60)][f]
        c.circle(cx, cy, 52 + (f % 2) * 4, fill=col + (70,)); c.circle(cx, cy, 42, fill=col)
    save_image(glow(c.image(), 5), E + 'Gauge/Soul_Anime.png')
    c = Canvas(85, 255)
    for i, (col, st) in enumerate([((120, 120, 128), INK), ((255, 255, 255), INK), ((255, 245, 180), (120, 90, 20))]):
        c.text(42.5, i * 85 + 44, '魂', 66, col, stroke=5, stroke_fill=st)
    save_image(glow(c.image(), 2), E + 'Gauge/Soul_Text.png')
    c = Canvas(90, 80)
    c.text(47, 20, 'クリア', 24, (150, 150, 158), stroke=3)
    c.text(47, 60, 'クリア', 24, (255, 255, 255), stroke=3)
    c.save(E + 'Gauge/Gauge_Clear_Text.png')

def popups():
    # 連打の扇(5コマ。閉じた形 → 開く)
    c = Canvas(380, 1200)
    spans = [4, 30, 55, 80, 78]
    for f, span in enumerate(spans):
        px, py = 193.5, f * 240 + 214
        R = 190
        a0, a1 = -90 - span, -90 + span
        c.d.pieslice([c.s(px - R), c.s(py - R), c.s(px + R), c.s(py + R)], a0, a1, fill=INK)
        c.d.pieslice([c.s(px - R + 6), c.s(py - R + 6), c.s(px + R - 6), c.s(py + R - 6)], a0 + 1, a1 - 1, fill=(250, 200, 60))

    c.save(E + 'Popup/Roll_Base.png')
    c = Canvas(89, 35); c.text(44.5, 18, '連打!!', 26, (255, 255, 255), stroke=3); c.save(E + 'Popup/Roll_Text.png')
    c = Canvas(284, 253)
    c.d.ellipse([c.s(18), c.s(20), c.s(268), c.s(200)], fill=INK)
    c.poly([(80, 180), (66, 242), (130, 194)], fill=INK)
    c.d.ellipse([c.s(24), c.s(26), c.s(262), c.s(194)], fill=(255, 252, 235))
    c.poly([(86, 182), (74, 230), (126, 192)], fill=(255, 252, 235))
    c.save(E + 'Popup/Balloon_Base.png')
    c = Canvas(390, 2880)
    for f in range(8):
        y0 = f * 360
        if f < 7:
            r = [28, 42, 60, 80, 120, 140, 166][f]
            cx, cy = 18 + r, y0 + 180 + (60 if f < 3 else 0)
            c.circle(cx, cy, r + 4, fill=INK)
            c.circle(cx, cy, r, fill=lerp(BALLOON, (255, 240, 170), f / 6))
            c.rect(6, cy - 8, 20, cy + 8, fill=BALLOON)
        else:
            cx, cy = 186, y0 + 180
            for k in range(14):
                a = 2 * math.pi * k / 14
                c.line([(cx + math.cos(a) * 130, cy + math.sin(a) * 130), (cx + math.cos(a) * 160, cy + math.sin(a) * 160)], (255, 255, 255), 6)
    c.save(E + 'Popup/Balloon_Anime.png')

def branch_popup():
    c = Canvas(308, 280)
    for row, txt, col in [(0, 'レベルアップ', (245, 140, 40)), (1, 'レベルダウン', (40, 130, 160))]:
        y = row * 140 + (20 if row == 0 else 42)
        c.rect(10, y, 250, y + 80, fill=INK, radius=40)
        c.rect(15, y + 5, 245, y + 75, fill=col, radius=35)
        ay = y - 8 if row == 0 else y + 88
        tip = y - 8 if row == 0 else y + 92
        base = y + 40
        c.poly([(255, base), (300, base), (277.5, tip)], fill=INK)
        c.poly([(260, base - (4 if row == 0 else -4)), (295, base - (4 if row == 0 else -4)), (277.5, tip + (8 if row == 0 else -8))], fill=col)
        c.text(130, y + 40, txt, 34, (255, 255, 255), stroke=4)
    c.save(E + 'MiniTaiko/Branch_Popup.png')

def scoreboard():
    c = Canvas(244, 320)
    for row, col in [(0, (170, 50, 50)), (1, (40, 120, 140))]:
        y = row * 160
        c.rect(17, y + 15, 219, y + 139, fill=(24, 24, 30), radius=10)
        c.rect(17, y + 15, 23, y + 139, fill=col)
        for i, label in enumerate(['良', '可', '不可', '連打数']):
            ly = y + 23 + i * 25.7 + 11.5
            c.text(77, ly, label, 16, [(255, 205, 60), (255, 255, 255), (130, 160, 255), (255, 205, 60)][i], stroke=2)
    c.save(E + 'Scoreboard/Base.png')

RANKS = [('E', (150, 150, 160)), ('D', (120, 170, 210)), ('C', (110, 200, 140)), ('B', (240, 200, 70)),
         ('A', (255, 150, 60)), ('S', (255, 110, 150)), ('SS', (190, 130, 255))]

def rank_letter(c, cx, cy, i, size):
    ch, col = RANKS[i]
    c.text(cx, cy, ch, size * (0.78 if len(ch) == 2 else 1), col, stroke=size * 0.08, stroke_fill=INK, bold=False)

def rank_symbols():
    # 0 が一番下(50万) → 6 が一番上(満点)
    c = Canvas(1400, 200)
    for i in range(7):
        rank_letter(c, i * 200 + 100, 100, i, 130)
    c.save(E + 'ScoreRankSymbol.png')

def backgrounds():
    import os
    root = OUT + '/' + E + 'Background/'
    def aup2(path, img, w, h, fade=False):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        if fade:
            # 0〜59 コマ(1秒)で 透明度 100→0、60〜119 コマはそのまま(Config.json の bgInEndFrame=60 から繰り返す)
            obj = lambda i, f0, f1, tr: f'''[{i}]
layer=0
frame={f0},{f1}
[{i}.0]
effect.name=画像ファイル
ファイル={img}
[{i}.1]
effect.name=標準描画
X=0.00
Y=0.00
Z=0.00
拡大率=100.000
透明度={tr}
合成モード=通常
'''
            with open(path, 'w', encoding='utf-8', newline='\r\n') as f:
                f.write(f'''[project]
version=2002100
[scene.0]
scene=0
name=Root
video.width={w}
video.height={h}
video.rate=60
video.scale=1
''' + obj(0, 0, 59, '100.00,0.00,直線移動,0') + obj(1, 60, 119, '0.00'))
            return
        with open(path, 'w', encoding='utf-8', newline='\r\n') as f:
            f.write(f'''[project]
version=2002100
[scene.0]
scene=0
name=Root
video.width={w}
video.height={h}
video.rate=60
video.scale=1
[0]
layer=0
frame=0,0
[0.0]
effect.name=画像ファイル
ファイル={img}
[0.1]
effect.name=標準描画
X=0.00
Y=0.00
Z=0.00
拡大率=100.000
透明度=0.00
合成モード=通常
''')
    def config(path, loop=None):
        with open(path, 'w', encoding='utf-8') as f:
            f.write('{\n  "songGenreID": "default"' + (f',\n  "bgInEndFrame": {loop}' if loop else '') + '\n}')
    def sky(w, h, top, bottom, seed, dots=True):
        c = Canvas(w, h)
        for y in range(h):
            c.rect(0, y, w, y + 1, fill=lerp(top, bottom, y / h))
        return c
    for kind, top, bottom in [('Normal_1P', (60, 40, 90), (110, 50, 80))]:
        d = root + f'Upper/0/{kind}/0/'
        sky(1920, 276, top, bottom, 5).save(E + f'Background/Upper/0/{kind}/0/bg.png')
        aup2(d + 'Anime.aup2', 'bg.png', 1920, 276)
    config(root + 'Upper/0/Config.json')
    for kind, top, bottom, seed in [('Normal/0', (34, 30, 48), (54, 40, 70), 9), ('Clear/0', (90, 76, 130), (130, 96, 150), 13)]:
        d = root + f'Lower/{kind}/0/'
        sky(1920, 540, top, bottom, seed).save(E + f'Background/Lower/{kind}/0/bg.png')
        aup2(d + 'Anime.aup2', 'bg.png', 1920, 540, fade=kind.startswith('Clear'))
        config(root + f'Lower/{kind}/Config.json', 60 if kind.startswith('Clear') else None)

def run():
    notes(); judge_frame(); se_notes(); lanes(); panel(); mini_taiko(); numbers(); course_symbols(); judge_text()
    hit_effects(); hit_explosion(); soul_explosion(); fireworks(); gogo_splash(); gauge(); popups(); branch_popup()
    scoreboard(); rank_symbols(); backgrounds()

if __name__ == '__main__':
    run()
