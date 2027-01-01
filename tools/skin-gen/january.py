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
GOLD, GOLD_LIGHT, GOLD_DARK = (240, 188, 34), (255, 226, 120), (176, 120, 8)

# ===== 一時停止（PlayPause.DrawPauseImages） =====
#   Panel：画面全体。Bar：1200×150 が縦3、画面の (360, 265+200i)。Select_Bar：1300×150 が縦3、(310, 265+200i)。押せる所は x 588〜1332・高さ 100
ITEMS = ('つづける', '最初からやりなおす', '曲選択にもどる')
def pause():
    c = Canvas(1920, 1080)
    c.rect(506, 128, 1414, 872, fill=(0, 0, 0, 90), radius=36)
    c.rect(500, 118, 1420, 862, fill=INK, radius=36)
    c.rect(507, 125, 1413, 855, fill=RIM, radius=30)
    c.rect(515, 133, 1405, 847, fill=(58, 50, 74), radius=24)
    c.rect(515, 133, 1405, 236, fill=DON, radius=24)
    c.rect(515, 200, 1405, 236, fill=DON)
    c.rect(515, 236, 1405, 243, fill=INK)
    c.text(960, 184, '一時停止', 60, WHITE, stroke=6)
    c.save(E + 'Pause/Panel.png')
    for rel, w, left, face, edge, ink in (('Bar', 1200, 228, (250, 246, 236), (150, 142, 160), (60, 50, 70)), ('Select_Bar', 1300, 278, (255, 168, 52), WHITE, WHITE)):
        c = Canvas(w, 450)
        on = rel == 'Select_Bar'
        for i, item in enumerate(ITEMS):
            y = i * 150 + 25
            g = 8 if on else 0   # 選んでいる方は、ひとまわり大きく
            c.rect(left - g, y - g + 5, left + 744 + g, y + 100 + g + 5, fill=(0, 0, 0, 80), radius=24)
            c.rect(left - g, y - g, left + 744 + g, y + 100 + g, fill=INK, radius=24)
            c.rect(left - g + 4, y - g + 4, left + 740 + g, y + 96 + g, fill=edge, radius=20)
            c.rect(left - g + 9, y - g + 9, left + 735 + g, y + 91 + g, fill=face, radius=16)
            c.text(left + 372, y + 49, item, 46 if on else 42, ink, stroke=5 if on else 0)
        c.save(E + f'Pause/{rel}.png')

# ===== 演奏中の「ベストスコア更新」（PlayHUD.DrawBestUpdate） =====
#   320×90 が縦7：0 札・1 字・2 黄色い光（足し算で重ねる）・3〜6 白い光が左から右へ
def score_record():
    c = Canvas(320, 630)
    def plate(y, grow, fill): c.rect(16 - grow, y + 14 - grow, 304 + grow, y + 74 + grow, fill=fill, radius=30 + grow)
    plate(0, 2, INK); plate(0, -1, WHITE); plate(0, -5, GOLD)
    c.rect(36, 23, 284, 31, fill=GOLD_LIGHT, radius=4)
    c.text(160, 90 + 43, 'ベストスコア更新', 29, WHITE, stroke=4)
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
    c.rect(4, 3, 433, 47, fill=INK, radius=22)
    c.rect(7, 6, 430, 44, fill=WHITE, radius=19)
    c.rect(10, 9, 427, 41, fill=GOLD, radius=16)
    c.rect(24, 11, 413, 17, fill=GOLD_LIGHT, radius=3)
    c.rect(284, 11, 422, 36, fill=INK, radius=12)
    c.poly([(408, 14), (416, 23), (411, 23), (411, 32), (405, 32), (405, 23), (400, 23)], fill=(255, 120, 60))
    c.save(R + 'BestScore_Plate.png')
    c = Canvas(150, 18)
    for i in range(10): c.text(i * 15 + 7.5, 9, str(i), 19, (255, 240, 170), bold=True)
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
    c.rect(18, 17, 934, 96, fill=INK, radius=39.5)
    c.rect(23, 22, 929, 91, fill=ACCENT, radius=34.5)
    c.rect(27, 26, 925, 87, fill=(58, 50, 74), radius=30.5)
    c.save(E + 'Information_Bar.png')

def pause_sound():
    import sounds as s
    s.save('Sound/EnsoGame/Pause.ogg', s.mix(0.45, [(0, s.bell(s.mtof(79), 0.4, 0.5)), (0.07, s.bell(s.mtof(72), 0.38, 0.5))]), peak=0.5)

if __name__ == '__main__':
    pause(); score_record(); result_best(); info_bar(); pause_sound()
