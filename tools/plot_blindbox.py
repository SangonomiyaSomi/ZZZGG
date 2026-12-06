"""画盲盒估值的分布曲线：三档场各自的整箱值对数正态 + 实测点。

用法: python tools/plot_blindbox.py
输出: docs/images/blindbox_dist.png（分布曲线）
      docs/images/blindbox_fit.png（基准价 vs 整箱值）
"""
import glob
import json
import math
import os
import statistics as st

import pyodbc
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")
OUT = os.path.join(ROOT, "docs", "images")
os.makedirs(OUT, exist_ok=True)

FONT = "C:/Windows/Fonts/msyh.ttc"
def font(size):
    try:
        return ImageFont.truetype(FONT, size)
    except Exception:
        return ImageFont.load_default()

conn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = conn.cursor()
items = {}
for auc, name, width, height, value in cur.execute(
        "select AuctionId, ItemName, WidthCells, HeightCells, ItemValue from tbCollection"):
    items[int(auc)] = (name, int(width), int(height), float(value))
by_name = {}
for auc, (name, w, h, v) in items.items():
    by_name.setdefault(name, (auc, w, h, v))

def base_value(entry):
    iid = entry.get("itemId")
    if iid in items:
        return items[iid][3]
    for key in (entry.get("correctedName"), entry.get("itemName")):
        if not key:
            continue
        key = key.rstrip("?").strip()
        if key in by_name:
            return by_name[key][3]
    return 0.0

rows = []
for path in sorted(glob.glob(os.path.join(ROOT, "data", "history", "settle-*.json"))):
    try:
        doc = json.load(open(path, encoding="utf-8"))
    except Exception:
        continue
    box = doc.get("boxValue")
    mode = (doc.get("auction") or {}).get("mode")
    if not box or not mode:
        continue
    total = sum(base_value(e) for e in doc.get("items") or [])
    if total <= 0:
        continue
    rows.append(dict(mode=mode, box=float(box), sum=total))

LABEL = {"common": "大众场", "newrich": "新贵场", "rich": "富豪场"}
COLOR = {"common": (60, 130, 220), "newrich": (230, 150, 40), "rich": (200, 70, 70)}
M = 1_000_000

def lognorm_pdf(x, mu, sigma):
    if x <= 0:
        return 0.0
    return math.exp(-((math.log(x) - mu) ** 2) / (2 * sigma * sigma)) / (x * sigma * math.sqrt(2 * math.pi))

def fmt(v):
    return f"{v/M:.2f}M" if v >= M else f"{v/1000:.0f}K"

def quantile(sub, p):
    xs = sorted(r["box"] for r in sub)
    if not xs:
        return 0
    idx = min(len(xs) - 1, max(0, int(round(p * (len(xs) - 1)))))
    return xs[idx]

W, H = 1240, 1640
img = Image.new("RGB", (W, H), (250, 250, 252))
d = ImageDraw.Draw(img)
d.text((40, 24), "整箱价值分布：对数正态模型 vs 实测", font=font(30), fill=(30, 30, 40))
d.text((40, 66), "曲线 = 该场次所有局「整箱 ÷ 识别基准价」的离散度；底部短线 = 每局实测箱值", font=font(17), fill=(110, 110, 120))

top = 110
panel_h = 430
gap = 70
for i, mode in enumerate(("common", "newrich", "rich")):
    sub = [r for r in rows if r["mode"] == mode]
    if not sub:
        continue
    boxes = [r["box"] for r in sub]
    ratios = [r["box"] / r["sum"] for r in sub]
    k = st.median(ratios)
    sigma = st.pstdev([math.log(x) for x in ratios])
    med = st.median(boxes)
    y0 = top + i * (panel_h + gap)
    x0, x1 = 110, W - 60
    base = y0 + panel_h - 46

    xmin = min(boxes) * 0.82
    xmax = max(boxes) * 1.18
    def sx(v):
        return x0 + (v - xmin) / (xmax - xmin) * (x1 - x0)

    # 面板背景与标题
    d.rectangle([x0 - 10, y0 - 6, x1 + 6, y0 + panel_h - 30], fill=(255, 255, 255), outline=(225, 225, 232))
    sigma_box = st.pstdev([math.log(b) for b in boxes])
    d.text((x0, y0 + 2), f"{LABEL[mode]}    n={len(sub)}    K={k:.3f}    σ(比例)={sigma:.3f}    σ(箱值)={sigma_box:.3f}",
           font=font(21), fill=(30, 30, 40))
    d.text((x0, y0 + 32), f"中位 {fmt(med)}    P10 {fmt(quantile(sub, 0.10))}    P90 {fmt(quantile(sub, 0.90))}",
           font=font(17), fill=(90, 90, 100))

    # 轴
    d.line([x0, base, x1, base], fill=(160, 160, 170), width=2)
    for j in range(5):
        v = xmin + (xmax - xmin) * j / 4
        px = sx(v)
        d.line([px, base, px, base + 7], fill=(150, 150, 160), width=2)
        lab = fmt(v)
        tw = d.textlength(lab, font=font(15))
        d.text((px - tw / 2, base + 12), lab, font=font(15), fill=(110, 110, 120))

    # 曲线：彩色 = 模型（比例 σ），灰色虚线 = 实测箱值自身的对数正态
    mu = math.log(med)
    mu_box = math.log(med)
    curve_top = y0 + 84
    curve_base = base - 6
    peak = max(
        max(lognorm_pdf(xmin + (xmax - xmin) * t / 400, mu, sigma),
            lognorm_pdf(xmin + (xmax - xmin) * t / 400, mu_box, sigma_box))
        for t in range(401))

    def draw_curve(sg, color, width, dash):
        pts = []
        for t in range(0, 401):
            v = xmin + (xmax - xmin) * t / 400
            pdf = lognorm_pdf(v, mu, sg)
            pts.append((sx(v), curve_base - (pdf / peak) * (curve_base - curve_top)))
        if dash:
            for a, b in zip(pts[0::2], pts[1::2]):
                d.line([a, b], fill=color, width=width)
        else:
            d.line(pts, fill=color, width=width, joint="curve")

    # 实测箱值直方图（画在曲线下面）
    nb = 14
    bw = (xmax - xmin) / nb
    counts = [0] * nb
    for b in boxes:
        idx = min(nb - 1, max(0, int((b - xmin) / bw)))
        counts[idx] += 1
    cmax = max(counts) if counts else 1
    hist_top = curve_base - 0.58 * (curve_base - curve_top)
    for ci, c in enumerate(counts):
        if c == 0:
            continue
        bx0 = sx(xmin + ci * bw) + 1
        bx1 = sx(xmin + (ci + 1) * bw) - 1
        by = curve_base - (c / cmax) * (curve_base - hist_top)
        d.rectangle([bx0, by, bx1, curve_base], fill=(228, 228, 234))

    draw_curve(sigma, COLOR[mode], 4, False)
    d.text((x1 - 250, curve_top - 4), "曲线=模型(比例)", font=font(14), fill=COLOR[mode])
    d.text((x1 - 250, curve_top + 18), "灰柱=实测箱值", font=font(14), fill=(150, 150, 160))

    # P10/P50/P90 竖线
    for p, lab in ((0.10, "P10"), (0.50, "P50"), (0.90, "P90")):
        v = quantile(sub, p)
        px = sx(v)
        for yy in range(int(curve_top), int(base), 9):
            d.line([px, yy, px, yy + 5], fill=(150, 150, 160), width=2)
        tw = d.textlength(lab, font=font(15))
        d.text((px - tw / 2, curve_top - 22), lab, font=font(15), fill=(120, 120, 130))

    # 实测 rug
    for b in boxes:
        px = sx(b)
        d.line([px, base - 2, px, base - 34], fill=COLOR[mode], width=2)

# 底部说明
d.text((40, H - 54), "模型：整箱 ≈ 识别基准价 × K，log(整箱/基准价) ~ N(log K, σ²)；P10/P90 = 中位 × e^(∓1.2816σ)",
       font=font(16), fill=(110, 110, 120))
img.save(os.path.join(OUT, "blindbox_dist.png"))
print("saved", os.path.join(OUT, "blindbox_dist.png"))

# ---- 第二张：基准价 vs 整箱值 ----
W2, H2 = 1240, 560
img2 = Image.new("RGB", (W2, H2), (250, 250, 252))
d2 = ImageDraw.Draw(img2)
d2.text((40, 22), "识别基准价 → 整箱价值（每档单独坐标，虚线为 y = K·x）", font=font(26), fill=(30, 30, 40))
sw = (W2 - 140) / 3
for i, mode in enumerate(("common", "newrich", "rich")):
    sub = [r for r in rows if r["mode"] == mode]
    if not sub:
        continue
    ratios = [r["box"] / r["sum"] for r in sub]
    k = st.median(ratios)
    ox = 70 + i * sw
    oy0, oy1 = 120, H2 - 70
    xs = [r["sum"] for r in sub]
    ys = [r["box"] for r in sub]
    xm, ym = max(xs) * 1.15, max(ys) * 1.15
    d2.rectangle([ox, oy0, ox + sw - 40, oy1], fill=(255, 255, 255), outline=(225, 225, 232))
    d2.text((ox + 8, oy0 + 6), LABEL[mode], font=font(18), fill=(30, 30, 40))
    def px(x): return ox + 26 + x / xm * (sw - 90)
    def py(y): return oy1 - 18 - y / ym * (oy1 - oy0 - 40)
    # 拟合线
    d2.line([px(0), py(0), px(xm), py(k * xm)], fill=COLOR[mode], width=2)
    for x, y in zip(xs, ys):
        cx, cy = px(x), py(y)
        d2.ellipse([cx - 4, cy - 4, cx + 4, cy + 4], fill=COLOR[mode])
    d2.text((ox + 8, oy1 - 34), f"K={k:.2f}", font=font(15), fill=(110, 110, 120))
img2.save(os.path.join(OUT, "blindbox_fit.png"))
print("saved", os.path.join(OUT, "blindbox_fit.png"))
