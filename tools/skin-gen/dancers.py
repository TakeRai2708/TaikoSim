# TaikoSim-Simple：演奏画面の下で踊る踊り子（お祭りの食べもの 5人）
#   12/22 たけらい「最近進めたので作れてないのがあったら今のうちにつくって。A-Style と R-Style は雰囲気だけ参考に」
#   形・顔・踊りはすべてここで考えたもの。1人につき絵は3枚（体・うで・あし）だけで、
#   Anime.aup2 で回したり動かしたりする（絵が少ないので軽く、BPM が変わってもなめらか）
#   python dancers.py で作り直す。踊りは POSES を書きかえる
import json, math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from PIL import ImageChops
from common import *

ROOT = 'Image/04.EnsoGame/Dancer/0/'
LINE = 5                       # 黒いふちの太さ
BODY_W, BODY_H = 260, 270      # 体の絵。下のまん中が腰
LIMB_W, ARM_H, LEG_H = 72, 124, 100
LIMB_TOP = 20                  # うで・あしの絵の、つけ根（回す軸）の高さ
CANVAS_W, CANVAS_H = 600, 1000 # aup2 の大きさ。まん中が足もと
HIP = 70                       # 足もとから腰まで
FLOOR = 1066                   # 足もとの y

def outlined(c, pts, fill, width=LINE):
    c.poly(pts, fill=INK)
    for x, y in pts: c.circle(x, y, width / 2, fill=INK)
    c.line(pts + [pts[0]], INK, width * 2)
    c.poly(pts, fill=fill)

def smooth(points, corner, steps=10):
    """角を丸めた多角形の点"""
    out, n = [], len(points)
    for i, p in enumerate(points):
        a, b = points[i - 1], points[(i + 1) % n]
        def toward(q):
            d = math.dist(p, q); k = min(corner, d * .48) / d
            return (p[0] + (q[0] - p[0]) * k, p[1] + (q[1] - p[1]) * k)
        s, e = toward(a), toward(b)
        for j in range(steps + 1):
            t = j / steps
            out.append(tuple((1 - t) ** 2 * s[k] + 2 * t * (1 - t) * p[k] + t * t * e[k] for k in (0, 1)))
    return out

def clipped(c, pts, draw):
    """pts の形の中だけに描く"""
    mask, layer = Canvas(c.w, c.h), Canvas(c.w, c.h)
    mask.poly(pts, fill=(255, 255, 255, 255))
    draw(layer)
    layer.im.putalpha(ImageChops.darker(layer.im.split()[3], mask.im.split()[3]))
    c.im.alpha_composite(layer.im)

def face(c, x, y, mouth='open', gap=27):
    for s in (-1, 1):
        c.circle(x + s * gap, y, 7.5, fill=INK)
        c.circle(x + s * gap - 2.2, y - 2.6, 2.6, fill=(255, 255, 255))
        c.circle(x + s * (gap + 18), y + 15, 8, fill=(255, 138, 128, 170))
    if mouth == 'open':
        c.d.pieslice([c.s(x - 12), c.s(y - 4), c.s(x + 12), c.s(y + 24)], 0, 180, fill=INK)
        c.d.pieslice([c.s(x - 7), c.s(y + 9), c.s(x + 7), c.s(y + 21)], 0, 180, fill=(236, 92, 84))
    else:
        c.d.arc([c.s(x - 10), c.s(y - 3), c.s(x + 10), c.s(y + 15)], 15, 165, fill=INK, width=c.s(4))

def headband(c, x, y, half, color, bend=5):
    """ねじりはちまき"""
    pts = [(x + half * (i / 12 - 1), y - bend * (1 - (i / 12 - 1) ** 2)) for i in range(25)]
    c.line(pts, INK, 25); c.line(pts, (250, 248, 240), 16)
    for i in range(1, 24, 3): c.line([(pts[i][0] - 4, pts[i][1] + 7), (pts[i][0] + 4, pts[i][1] - 7)], color, 5)
    for dx, dy in ((20, -18), (24, 6)):
        c.line([(x + half - 4, y), (x + half + dx, y + dy)], INK, 17); c.line([(x + half - 4, y), (x + half + dx, y + dy)], (250, 248, 240), 8)
    c.circle(x + half - 2, y, 11, fill=INK); c.circle(x + half - 2, y, 7, fill=color)

X, B = BODY_W / 2, BODY_H - 8   # まん中・体の下の端

def onigiri(c):
    shape = smooth([(X, B - 222), (X + 122, B), (X - 122, B)], 62)
    outlined(c, shape, (252, 250, 244))
    clipped(c, shape, lambda l: (l.rect(0, B - 12, BODY_W, B + 9, fill=(226, 224, 214)),
        l.rect(X - 48, B - 62, X + 48, B + 9, fill=INK), l.rect(X - 43, B - 57, X + 43, B + 9, fill=(38, 62, 52)),
        l.line([(X - 30, B - 40), (X - 12, B - 46)], (72, 104, 88), 4), l.line([(X + 8, B - 26), (X + 28, B - 32)], (72, 104, 88), 4)))
    face(c, X, B - 104)
    headband(c, X, B - 146, 62, DON)

def ice(c):
    top = smooth([(X - 100, B - 92), (X - 74, B - 178), (X - 6, B - 222), (X + 68, B - 184), (X + 100, B - 92)], 44)
    outlined(c, top, (236, 246, 252))
    clipped(c, top, lambda l: (l.poly(smooth([(X - 90, B - 230), (X + 90, B - 230), (X + 84, B - 140), (X + 50, B - 156), (X + 26, B - 128), (X - 8, B - 150), (X - 42, B - 130), (X - 84, B - 158)], 18), fill=(120, 206, 90)),
        l.circle(X - 30, B - 190, 9, fill=(190, 236, 160)), l.circle(X - 12, B - 202, 5, fill=(190, 236, 160))))
    cup = smooth([(X - 108, B - 104), (X + 108, B - 104), (X + 74, B), (X - 74, B)], 16)
    outlined(c, cup, (250, 250, 250))
    clipped(c, cup, lambda l: [l.poly([(X + s - 9, B - 110), (X + s + 9, B - 110), (X + s * .7 + 7, B + 8), (X + s * .7 - 7, B + 8)], fill=(70, 170, 214)) for s in (-92, -62, 62, 92)])
    face(c, X, B - 66, gap=24)
    c.line([(X + 40, B - 196), (X + 74, B - 256)], INK, 19); c.line([(X + 40, B - 196), (X + 74, B - 256)], (255, 176, 60), 10)

def ramune(c):
    shape = smooth([(X - 28, B - 250), (X + 28, B - 250), (X + 30, B - 196), (X + 22, B - 178), (X + 72, B - 138), (X + 72, B), (X - 72, B), (X - 72, B - 138), (X - 22, B - 178), (X - 30, B - 196)], 24)
    outlined(c, shape, (150, 222, 226))
    clipped(c, shape, lambda l: (l.rect(0, B - 118, BODY_W, B + 9, fill=(196, 242, 240)), l.rect(X + 52, B - 260, X + 90, B + 9, fill=(108, 188, 200)),
        l.rect(X - 58, B - 128, X - 48, B - 24, fill=(236, 253, 252), radius=5)))
    c.rect(X - 35, B - 262, X + 35, B - 234, fill=INK, radius=10); c.rect(X - 30, B - 257, X + 30, B - 239, fill=(74, 128, 220), radius=6)
    c.circle(X, B - 199, 15, fill=INK); c.circle(X, B - 199, 11, fill=(240, 252, 255)); c.circle(X - 3, B - 203, 4, fill=(120, 200, 220))
    face(c, X, B - 82, gap=24)
    for x, y, r in ((X + 30, B - 20, 5), (X - 24, B - 30, 4), (X + 40, B - 128, 5)): c.circle(x, y, r, fill=(244, 254, 254))

def dango(c):
    c.line([(X, B - 262), (X, B - 180)], INK, 19); c.line([(X, B - 257), (X, B - 180)], (222, 182, 120), 9)
    def ball(y, r, col, dark):
        c.circle(X, y, r + LINE, fill=INK); c.circle(X, y, r, fill=dark); c.circle(X - 3, y - 4, r - 5, fill=col)
    ball(B - 46, 51, (150, 206, 120), (120, 178, 92))
    ball(B - 190, 42, (255, 172, 190), (232, 138, 162))
    ball(B - 122, 58, (252, 248, 238), (226, 218, 202))
    face(c, X, B - 126, gap=22)
    c.circle(X - 18, B - 206, 7, fill=(255, 222, 230))

def konpeito(c):
    pts = []
    for i in range(180):
        a = i / 180 * math.tau - math.pi / 2
        r = 94 + 13 * math.cos((a + math.pi / 2) * 10)
        pts.append((X + r * math.cos(a), B - 112 + r * math.sin(a)))
    outlined(c, pts, (255, 214, 74))
    clipped(c, pts, lambda l: (l.circle(X + 26, B - 84, 124, fill=(246, 184, 40)), l.circle(X - 6, B - 118, 102, fill=(255, 214, 74)), l.circle(X - 48, B - 168, 11, fill=(255, 242, 180)), l.circle(X - 64, B - 146, 6, fill=(255, 242, 180))))
    face(c, X, B - 104)
    headband(c, X, B - 152, 74, (58, 140, 220), 8)

#            体・うで・あしの色・手首と足の色・肩の位置（まん中から）
TYPES = [(onigiri, (252, 250, 244), DON, 78), (ice, (120, 206, 90), (70, 170, 214), 86), (ramune, (150, 222, 226), (74, 128, 220), 70),
         (dango, (255, 172, 190), (120, 178, 92), 50), (konpeito, (255, 214, 74), (246, 140, 50), 80)]

def limb(c, length, fill, tip, foot):
    x, end = LIMB_W / 2, length - 24
    c.line([(x, LIMB_TOP), (x, end)], INK, 25)
    c.circle(x, LIMB_TOP, 12.5, fill=INK)
    if foot:
        c.d.ellipse([c.s(x - 31), c.s(end - 13), c.s(x + 31), c.s(end + 21)], fill=INK); c.d.ellipse([c.s(x - 26), c.s(end - 8), c.s(x + 26), c.s(end + 16)], fill=tip)
    else:
        c.circle(x, end, 20, fill=INK); c.circle(x, end, 15, fill=(255, 255, 255))
    c.line([(x, LIMB_TOP), (x, end - (4 if foot else 17))], fill, 15)
    c.circle(x, LIMB_TOP, 7.5, fill=fill)
    if not foot: c.rect(x - 14, end - 23, x + 14, end - 12, fill=INK, radius=4); c.rect(x - 10, end - 21, x + 10, end - 14, fill=tip, radius=2)

# ===== 踊り =====
# (体のかたむき°, たての縮み, はねる高さ, 左うで°, 右うで°, 左あし°, 右あし°)
#   うでは 0 = 下、90 = 横、180 = 上。あしは外へ開く角度。半拍ごとに1つ、2小節（8拍）で1周
DIP = (0, .95, 0, 62, 62, 4, 4)
L = (-8, 1.02, 0, 146, 48, 2, 10); R = (8, 1.02, 0, 48, 146, 10, 2)
JUMP = (0, 1.05, 34, 166, 166, 26, 26); LAND = (0, .90, 0, 30, 30, 10, 10)
KICK_L = (7, 1.01, 0, 96, 122, 44, 0); KICK_R = (-7, 1.01, 0, 122, 96, 0, 44)
POSES = [L, DIP, R, DIP, L, DIP, JUMP, LAND, KICK_L, DIP, KICK_R, DIP, KICK_L, DIP, JUMP, LAND]
HALF = 30
EASE = '直線移動(時間制御),0|0.42,0,0.42,0'
OUT_EASE, IN_EASE = '直線移動(時間制御),0|0.15,0.55,0.5,0', '直線移動(時間制御),0|0.5,0,0.3,0.6'

def track(a, b, ease): return f'{a:.3f}' if abs(a - b) < 1e-6 else f'{a:.3f},{b:.3f},{ease}'

def clip(keys, rel, shoulder):
    """keys = [(コマ, ポーズ, 全体の下へのずれ, ここから次までの動き方)]。最後の1つは終わりのポーズ"""
    out, n = [], 0
    def add(layer, a, b, *effects):
        nonlocal n
        out.append(f'[{n}]\nlayer={layer}\nframe={a},{b}')
        for i, e in enumerate(effects): out.append(f'[{n}.{i}]\n' + '\n'.join(f'{k}={v}' for k, v in e))
        n += 1
    for (f0, p, y0, ease), (f1, q, y1, _) in zip(keys, keys[1:]):
        t = lambda i, sign=1: track(p[i] * sign, q[i] * sign, ease)
        def group(targets, **v): return [('effect.name', 'グループ制御')] + list(v.items()) + [('拡大率', '100.000'), ('対象レイヤー数', targets)]
        def picture(name): return [('effect.name', '画像ファイル'), ('ファイル', name)]
        def draw(x, y, cy, rot): return [('effect.name', '標準描画'), ('X', f'{x:.2f}'), ('Y', f'{y:.2f}'), ('中心X', '0.00'), ('中心Y', f'{cy:.2f}'),
                                         ('Z軸回転', rot), ('拡大率', '100.000'), ('透明度', '0.00'), ('合成モード', '通常')]
        last = f1 - 1
        add(0, f0, last, group(0, X='0.00', Y=track(y0 - p[2], y1 - q[2], ease)))
        for side, i in ((-1, 5), (1, 6)):
            add(1 if side < 0 else 2, f0, last, picture('leg.png'), draw(side * 34, -HIP, LIMB_TOP - LEG_H / 2, t(i, -side)))
        # 体とうで：足もとを軸に、かたむけて・のびちぢみ
        add(3, f0, last, group(3, X='0.00', Y='0.00', **{'Z軸回転': t(0)}),
            [('effect.name', '拡大率'), ('拡大率', '100.000'), ('X', track(200 - p[1] * 100, 200 - q[1] * 100, ease)), ('Y', track(p[1] * 100, q[1] * 100, ease))])
        add(4, f0, last, picture('body.png'), draw(0, -HIP + 12, BODY_H / 2, '0.00'))
        for side, i in ((-1, 3), (1, 4)):
            add(5 if side < 0 else 6, f0, last, picture('arm.png'), draw(side * shoulder, -HIP - 78, LIMB_TOP - ARM_H / 2, t(i, -side)))
    path = os.path.join(OUT, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w', encoding='utf-8', newline='\r\n') as f:
        f.write(f'[project]\nversion=2002100\n[scene.0]\nscene=0\nname=Root\nvideo.width={CANVAS_W}\nvideo.height={CANVAS_H}\nvideo.rate=60\nvideo.scale=1\n' + '\n'.join(out) + '\n')

def run():
    n = len(POSES)
    loop = [(i * HALF, POSES[i % n], 0, EASE) for i in range(n + 1)]
    up = (0, 1.05, 0, 166, 166, 26, 26)
    start = [(0, up, 460, OUT_EASE), (56, up, -76, IN_EASE), (84, up, 0, EASE), (96, (0, .84, 0, 40, 40, 14, 14), 0, EASE), (120, POSES[0], 0, EASE)]
    for i, (body, fill, tip, shoulder) in enumerate(TYPES):
        # aup2 は、同じフォルダにある絵を使うので、In と Loop の両方に置く
        for part in ('In', 'Loop'):
            c = Canvas(BODY_W, BODY_H); body(c); c.save(f'{ROOT}{i}/{part}/body.png')
            c = Canvas(LIMB_W, ARM_H); limb(c, ARM_H, fill, tip, False); c.save(f'{ROOT}{i}/{part}/arm.png')
            c = Canvas(LIMB_W, LEG_H); limb(c, LEG_H, fill, tip, True); c.save(f'{ROOT}{i}/{part}/leg.png')
        clip(start, f'{ROOT}{i}/In/Anime.aup2', shoulder)
        clip(loop, f'{ROOT}{i}/Loop/Anime.aup2', shoulder)
        xs = [x - CANVAS_W // 2 for x in (960, 640, 1280, 320, 1600)]; ys = [FLOOR - CANVAS_H // 2] * 5
        config = {'inMotionMeasureCount': 1, 'loopMotionMeasureCount': 2, 'outMotionMeasureCount': 1,
                  'inMotionBasePoint': 0, 'loopMotionBasePoint': 0, 'outMotionBasePoint': 0}
        for k in ('In', 'Loop', 'Out'): config[f'dancer{k}X'] = xs; config[f'dancer{k}Y'] = ys
        config.update(useSameImageForInOut=True, useSameMotionForInOut=True)
        write_json(f'{ROOT}{i}/Config.json', config)
    write_json(ROOT + 'MainConfig.json', {'dancerShowCount': 5, 'dancerTypeLock': [0, 1, 2, 3, 4], 'dancerGaugePercent': [0, 0, 0, 50, 100],
                                         'forceDrawBeforeCurtain': False, 'songGenreID': 'default'})

def write_json(rel, value):
    path = os.path.join(OUT, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w', encoding='utf-8', newline='\r\n') as f: json.dump(value, f, ensure_ascii=False, indent=2)

if __name__ == '__main__':
    run()
