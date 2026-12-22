# TaikoSim-Simple：12月に足した機能の絵のうち、シンプルに無かったもの（12/22 たけらい「作れてないのがあったら今のうちにつくって」）
#   コンボの節目の札・曲の板のスコアランク・お気に入りのハート・演奏オプションのアイコン・左のパネルの柄（段位と、オンライン3人の段のすき間）
#   大きさと並びはゲームのコードが決めているもの（A-Style と同じ）。絵柄はすべてここで描く
import math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import *
from play import RANKS
from crowns import COURSES

E = 'Image/04.EnsoGame/'
S = 'Image/02.SongSelect/'
O = 'Image/99.Common/Option_Icon/'
WHITE = (255, 255, 255)

# ===== コンボの節目の札（50、以降100ごと） =====
#   Combo_Base.png：540×230 が 横2（1P 赤・2P 青）× 縦3（閉じた・開き途中・開いた）
#   数字のまん中は (186, 107)、「コンボ!」は (288, 111) から 117×46（PlayerEffects.DrawMilestone）
def combo():
    c = Canvas(1080, 690)
    for col, (main, dark) in enumerate(((DON, DON_DARK), ((58, 140, 220), (28, 88, 160)))):
        for row, right in enumerate((112, 300, 436)):
            x, y, left = col * 540, row * 230, 58
            top, bottom = y + 42, y + 172
            c.rect(x + left + 4, top + 8, x + right + 4, bottom + 8, fill=(0, 0, 0, 70), radius=10)
            c.rect(x + left, top, x + right, bottom, fill=INK, radius=10)
            c.rect(x + left + 5, top + 5, x + right - 5, bottom - 5, fill=main, radius=6)
            if right - left > 80:
                c.rect(x + left + 18, top + 18, x + right - 18, bottom - 18, fill=(255, 250, 236), radius=4)
                c.rect(x + left + 18, bottom - 27, x + right - 18, bottom - 18, fill=(240, 228, 204), radius=4)
            for bar in (left - 14, right - 14):   # 両はしの棒
                c.rect(x + bar, top - 15, x + bar + 28, bottom + 15, fill=INK, radius=9)
                c.rect(x + bar + 5, top - 10, x + bar + 23, bottom + 10, fill=dark, radius=6)
                c.rect(x + bar + 8, top - 6, x + bar + 12, bottom + 6, fill=lerp(main, WHITE, .45), radius=2)
                for dot in (top + 3, bottom - 3): c.circle(x + bar + 14, dot, 5, fill=ACCENT)
    c.save(E + 'Popup/Combo_Base.png')
    fit_digits(E + 'Popup/Combo_Number.png', 76, 90, [(DON, INK, 5), ((58, 140, 220), INK, 5)], 92, stroke=5)
    c = Canvas(117, 46)
    c.text(58, 23, 'コンボ!', 31, ACCENT, stroke=4)
    c.save(E + 'Popup/Combo_Text.png')

# ===== スコアランクの印 =====
#   曲の板の左はし：80×80 が 横7（E〜SS）× 縦5（難易度）。王冠の印（ClearType_Symbol.png）と同じ並べ方・同じ丸
def ranks():
    c = Canvas(560, 400)
    for row, (ch, col) in enumerate(COURSES):
        for i, (letter, color) in enumerate(RANKS):
            x, y = i * 80, row * 80
            c.text(x + 35, y + 38, letter, 40 if len(letter) == 2 else 54, color, stroke=5)
            c.circle(x + 62, y + 60, 14, fill=INK); c.circle(x + 62, y + 60, 11.5, fill=col)
            c.text(x + 62, y + 60.5, ch, 15, WHITE, bold=True)
    c.save(S + 'ScoreRank_Symbol.png')
    c = Canvas(350, 40)   # 難易度の板：50×40 が横7
    for i, (letter, color) in enumerate(RANKS): c.text(i * 50 + 25, 20, letter, 25 if len(letter) == 2 else 30, color, stroke=3.5)
    c.save(S + 'Difficulty_Select/ScoreRank.png')

# ===== お気に入りのハート（108×108。ハートはまん中の 64×60 くらい） =====
def heart():
    def shape(k):
        pts = []
        for i in range(120):
            t = i / 120 * math.tau
            pts.append((54 + 16 * math.sin(t) ** 3 * k, 52 - (13 * math.cos(t) - 5 * math.cos(2 * t) - 2 * math.cos(3 * t) - math.cos(4 * t)) * k))
        return pts
    c = Canvas(108, 108)
    c.poly([(x, y + 3) for x, y in shape(2.02)], fill=(0, 0, 0, 70))
    c.poly(shape(2.02), fill=INK); c.poly(shape(1.80), fill=WHITE); c.poly(shape(1.56), fill=(255, 84, 120))
    c.circle(42, 44, 5, fill=(255, 190, 205)); c.circle(37, 52, 2.6, fill=(255, 190, 205))
    c.save(S + 'Popup/Favorite.png')

# ===== 演奏オプションのアイコン（1コマ 40×40。コマ0 は空） =====
def options():
    def sheet(name, cells):
        c = Canvas(40 * len(cells), 40)
        for i, cell in enumerate(cells):
            if cell is None: continue
            color, draw = cell
            x = i * 40
            c.rect(x + 1, 1, x + 39, 39, fill=INK, radius=9)
            c.rect(x + 4, 4, x + 36, 36, fill=color, radius=6)
            c.rect(x + 6, 5.5, x + 34, 8, fill=lerp(color, WHITE, .5), radius=1.2)
            draw(c, x)
        c.save(O + name)
    def label(text, size, y=21): return lambda c, x: c.text(x + 20, y, text, size, WHITE, stroke=2.4)
    def arrow(c, x0, y0, x1, color):
        d = 1 if x1 > x0 else -1
        for col, w, g in ((INK, 9, 2.4), (color, 4.2, 0)):
            c.line([(x0, y0), (x1 - d * 5, y0)], col, w)
            c.poly([(x1 + d * g * 1.4, y0), (x1 - d * (7 + g), y0 - 6 - g), (x1 - d * (7 + g), y0 + 6 + g)], fill=col)
    def doron(c, x):   # だんだん消える音符
        for cx, a in ((13, 255), (22, 130), (30, 60)):
            c.circle(x + cx, 21, 7.6, fill=INK + (a,)); c.circle(x + cx, 21, 5.4, fill=WHITE + (a,))
    def swap(c, x): arrow(c, x + 9, 15, x + 32, DON); arrow(c, x + 31, 27, x + 8, (70, 180, 230))
    def dice(pips):
        def draw(c, x):
            c.rect(x + 9, 9, x + 31, 32, fill=INK, radius=6); c.rect(x + 11.5, 11.5, x + 28.5, 29.5, fill=WHITE, radius=4)
            for px, py in pips: c.circle(x + 20 + px * 5.2, 20.5 + py * 5.2, 2.3, fill=DON if len(pips) == 2 else INK)
        return draw
    speed = lambda v: label(v, 17)
    def tempo(v): return lambda c, x: (c.text(x + 20, 14.5, '♪', 13, WHITE, stroke=2), c.text(x + 20, 27, v, 14, WHITE, stroke=2.2))
    yellow, green, purple, red, teal = (236, 164, 22), (96, 176, 84), (138, 100, 206), (222, 74, 74), (38, 158, 168)
    sheet('Speed.png', [None] + [(yellow, speed(v)) for v in '1.1 1.2 1.3 1.4 1.5 1.6 1.7 1.8 1.9 2.0 2.5 3.0 3.5 4.0'.split()])
    sheet('PlaySpeed.png', [None if v == '-' else (teal, tempo(v)) for v in '0.5 0.6 0.7 0.8 0.9 - 1.1 1.2 1.3 1.4 1.5 2.0'.split()])
    sheet('Doron.png', [None, (purple, doron)])
    sheet('Abekobe.png', [None, ((120, 128, 146), swap)])
    sheet('Random.png', [None, (green, dice([(-1, -1), (1, 1)])), (red, dice([(-1, -1), (1, -1), (0, 0), (-1, 1), (1, 1)]))])
    sheet('Auto.png', [None, ((62, 108, 200), label('AUTO', 10.5, 20.5))])

# ===== 左のパネルの柄（498×264。上下 12px は黒いふち、柄は横 247px でくり返す） =====
#   ゲームが (30, 132) の色を元に、段の色へぬりかえる（RecoloredBars）。なので (30, 132) には柄を置かない
def panel():
    base = (40, 96, 128)
    light, dark = lerp(base, WHITE, .13), lerp(base, (0, 0, 0), .16)
    c = Canvas(498, 264, base + (255,))
    step = 247 / 3
    # 柄は、輪と、ななめに並ぶひし形。横 3つ・縦 3つで 247×240
    for col in range(-1, 7):
        for row in range(-1, 4):
            x, y = (col + .5) * step + 24, 12 + (row + .5) * 80
            if (col + row) % 3 != 0:
                c.circle(x, y, 27, outline=light, width=6); c.circle(x, y, 13, fill=light)
            else:
                for r, col2 in ((27, light), (19, base), (11, dark)): c.poly([(x, y - r), (x + r, y), (x, y + r), (x - r, y)], fill=col2)
    c.rect(-2, -2, 500, 11, fill=(0, 0, 0)); c.rect(-2, 252, 500, 266, fill=(0, 0, 0)); c.rect(493, -2, 500, 266, fill=(0, 0, 0))
    c.save('Image/08.DanGame/MiniTaiko/Background.png')

def run():
    combo(); ranks(); heart(); options(); panel()

if __name__ == '__main__':
    run()
