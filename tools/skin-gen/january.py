# TaikoSim-Simple：12/22 のあとに足した機能の絵（1/2 たけらい「もし新しく作った機能で素材かできてなかったらやっておいて」）
#   一時停止のメニュー・演奏中の「ベストスコア更新」・リザルトの「ベストスコア更新」・お知らせの帯・一時停止の音
#   大きさと並びは、ゲームのコードが決めているもの。絵柄はすべてここで描く（動く光の粒ともやは、ゲームが描くので絵は無い）
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import *
import numpy as np

E = 'Image/04.EnsoGame/'
R = 'Image/05.Result/'
WHITE = (255, 255, 255)
GOLD = (255, 200, 72)
# 絵柄はモダンに（1/2 たけらい「シンプルスキンちょっとモダンな感じだからそれを意識して」）：
#   スコアボードと同じ、暗くて平らな板・細い線・ワンポイントの色。太いふちと、字のふちは使わない
PLATE, LINE, SOFT = (26, 27, 36), (255, 255, 255, 46), (206, 208, 220)

def plate(c, x0, y0, x1, y1, radius, accent=None, bar=6, face=PLATE, line=LINE):
    """細い線でかこんだ平らな板。左のはしに色の帯"""
    c.rect(x0, y0, x1, y1, fill=face, radius=radius)
    if accent:
        h = (y1 - y0) * .5
        c.rect(x0 + 12, (y0 + y1 - h) / 2, x0 + 12 + bar, (y0 + y1 + h) / 2, fill=accent, radius=bar / 2)
    c.rect(x0 + .75, y0 + .75, x1 - .75, y1 - .75, outline=line, width=1.5, radius=radius - .75)

# ===== 一時停止（PlayPause.DrawPauseImages） =====
#   Panel：画面全体。Bar：1200×150 が縦3、画面の (360, 265+200i)。Select_Bar：1300×150 が縦3、(310, 265+200i)。押せる所は x 588〜1332・高さ 100
ITEMS = ('つづける', '最初からやりなおす', '曲選択にもどる')
def icon(c, kind, x, y, col, back):
    if kind == 0: c.poly([(x - 10, y - 15), (x - 10, y + 15), (x + 16, y)], fill=col)
    elif kind == 1:
        c.d.arc([c.s(x - 15), c.s(y - 15), c.s(x + 15), c.s(y + 15)], -20, 270, fill=col, width=int(c.s(4.5)))
        c.poly([(x - 1, y - 22), (x - 1, y - 4), (x + 12, y - 13)], fill=col)
    else:
        for k in (-11, 0, 11): c.rect(x - 15, y + k - 2.2, x + 16, y + k + 2.2, fill=col, radius=2.2)

def pause():
    shadow = Canvas(1920, 1080)
    shadow.rect(500, 136, 1420, 880, fill=(0, 0, 0, 150), radius=32)
    im = shadow.image().filter(ImageFilter.GaussianBlur(26))
    c = Canvas(1920, 1080)
    plate(c, 500, 118, 1420, 862, 32, face=(26, 27, 36, 244))
    c.rect(588, 164, 596, 210, fill=DON, radius=4)
    c.text(620, 186, '一時停止', 50, WHITE, anchor='lm')
    c.rect(588, 240, 1332, 241.5, fill=(255, 255, 255, 36))
    im.alpha_composite(c.image())
    save_image(im, E + 'Pause/Panel.png')
    for rel, w, left in (('Bar', 1200, 228), ('Select_Bar', 1300, 278)):
        c = Canvas(w, 450)
        on = rel == 'Select_Bar'
        for i, item in enumerate(ITEMS):
            y = i * 150 + 25
            c.rect(left, y, left + 744, y + 100, fill=DON if on else (46, 48, 61), radius=20)
            col = WHITE if on else SOFT
            icon(c, i, left + 62, y + 50, col, None)
            c.text(left + 112, y + 48, item, 38, col, anchor='lm', bold=True)
        c.save(E + f'Pause/{rel}.png')

# ===== 演奏中の「ベストスコア更新」（PlayHUD.DrawBestUpdate） =====
#   320×90 が縦7：0 札・1 字・2 黄色い光（足し算で重ねる）・3〜6 白い光が左から右へ
def score_record():
    c = Canvas(320, 630)
    plate(c, 16, 14, 304, 74, 16, GOLD, line=(255, 200, 72, 150))
    c.text(166, 90 + 43, 'ベストスコア更新', 28, WHITE)
    im = np.array(c.image()).astype(np.float32)
    # 黄色い光：札の形をぼかして、外へなめらかに消す
    yy, xx = np.mgrid[0:90, 0:320].astype(np.float32)
    dx, dy = np.maximum(np.abs(xx - 159.5) - 114, 0), np.maximum(np.abs(yy - 44) - 2, 0)
    d = np.sqrt(dx * dx + dy * dy)
    edge = np.clip(np.minimum(np.minimum(xx, 319 - xx), np.minimum(yy, 89 - yy)) / 8, 0, 1)
    im[180:270, :, :3] = (255, 176, 20)
    im[180:270, :, 3] = 235 * np.clip(1 - (d - 20) / 24, 0, 1) ** 1.6 * edge
    inside = d <= 25
    for k in range(4):
        center = 52 + k * 72 - (yy - 44) * .35
        im[270 + k * 90:360 + k * 90, :, :3] = 255
        im[270 + k * 90:360 + k * 90, :, 3] = np.where(inside, 210 * np.clip(1 - np.abs(xx - center) / 34, 0, 1) ** .8, 0)
    save_image(Image.fromarray(np.clip(im, 0, 255).astype(np.uint8), 'RGBA'), E + 'MiniTaiko/ScoreRecord_Panel.png')

# ===== リザルトの「ベストスコア更新」（ResultScene.DrawBestRecordImages） =====
#   札 437×54（字の真ん中は (142, 23.5)、増えた点の右はしは x 394・高さ 14〜32、その右に ↑）・数字 15×18 が横10・光 444×72・白い光 185×56
def result_best():
    c = Canvas(437, 54)
    plate(c, 3, 2, 434, 48, 13, GOLD, line=(255, 200, 72, 150))
    c.line([(415, 32), (415, 16)], fill=GOLD, width=3)
    c.line([(409, 22), (415, 15.5), (421, 22)], fill=GOLD, width=3)
    c.save(R + 'BestScore_Plate.png')
    c = Canvas(150, 18)
    for i in range(10): c.text(i * 15 + 7.5, 9, str(i), 19, GOLD, bold=True)
    c.save(R + 'BestScore_Number.png')
    yy, xx = np.mgrid[0:72, 0:444].astype(np.float32)
    dx, dy = np.maximum(np.abs(xx - 221.5) - 192, 0), np.abs(yy - 35.5)
    a = 255 * np.clip(1 - (np.sqrt(dx * dx + dy * dy) - 20) / 15, 0, 1)
    im = np.zeros((72, 444, 4), np.uint8); im[..., :3] = (255, 236, 120); im[..., 3] = a
    save_image(Image.fromarray(im, 'RGBA'), R + 'BestScore_Effect.png')
    yy, xx = np.mgrid[0:56, 0:185].astype(np.float32)
    im = np.zeros((56, 185, 4), np.uint8); im[..., :3] = 255; im[..., 3] = 220 * np.clip(1 - np.abs(xx - 92 + (yy - 28) * .6) / 60, 0, 1) ** 1.2
    save_image(Image.fromarray(im, 'RGBA'), R + 'BestScore_SlashEffect.png')

# ===== お知らせの帯（InfoBar。左右 70px は伸び縮みしない） =====
def info_bar():
    c = Canvas(940, 110)
    plate(c, 20, 20, 932, 93, 18, GOLD)
    c.save(E + 'Information_Bar.png')

def pause_sound():
    import sounds as s
    s.save('Sound/EnsoGame/Pause.ogg', s.mix(0.45, [(0, s.bell(s.mtof(79), 0.4, 0.5)), (0.07, s.bell(s.mtof(72), 0.38, 0.5))]), peak=0.5)

if __name__ == '__main__':
    pause(); score_record(); result_best(); info_bar(); pause_sound()
