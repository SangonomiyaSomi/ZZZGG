"""概率分析图表：品质分布、校准、留出 log-loss 与学习曲线。

读 data/prob_analysis.json（先跑 tools/prob_analysis.py）。
输出:
  docs/images/quality_dist.png
  docs/images/prob_calibration.png
  docs/images/prob_logloss.png

用法: python tools/prob_plots.py
"""
import json
import math
import os

from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "docs", "images")
os.makedirs(OUT, exist_ok=True)
FONT = "C:/Windows/Fonts/msyh.ttc"


def font(size):
    try:
        return ImageFont.truetype(FONT, size)
    except Exception:
        return ImageFont.load_default()


data = json.load(open(os.path.join(ROOT, "data", "prob_analysis.json"), encoding="utf-8"))
MODES = ["common", "newrich", "rich"]
LABEL = {"common": "大众场", "newrich": "新贵场", "rich": "富豪场"}
COLOR = {"common": (52, 108, 166), "newrich": (196, 132, 40), "rich": (163, 60, 60)}
GRAY = (206, 206, 214)
DARK = (32, 34, 42)
MUTED = (110, 112, 122)
QUAL = ["C", "B", "A", "S", "Z"]


def fmt_pct(v):
    return f"{v * 100:.1f}%"


# ---------------- 图1 品质分布 ----------------
def quality_chart():
    Wd, Hd = 1240, 1080
    img = Image.new("RGB", (Wd, Hd), (255, 255, 255))
    d = ImageDraw.Draw(img)
    d.text((48, 28), "品质分布（分场次）：实测占比 vs 全库基线", font=font(30), fill=DARK)
    d.text((48, 70), "彩色 = 该场次 84 局结算的件数占比    灰色 = 全库 355 件的品质构成（不分场次，相当于「不做场次加权」）",
           font=font(16), fill=MUTED)

    top = 130
    ph = 280
    for pi, mode in enumerate(MODES):
        y0 = top + pi * (ph + 40)
        x0, x1 = 130, Wd - 90
        base = y0 + ph - 40
        obs = data["quality_obs"][mode]
        mod = data["baseline_quality"]
        total = sum(obs.values())
        omax = max([mod.get(q, 0) for q in QUAL] + [obs.get(q, 0) / total for q in QUAL] + [0.01])
        ymax = omax * 1.18

        d.text((x0, y0 - 26), f"{LABEL[mode]}   n={total} 件（实测）", font=font(20), fill=COLOR[mode])
        # 网格
        for k in range(5):
            yy = base - (k / 4) * (ph - 80) * (ymax / ymax)
            d.line([(x0, yy), (x1, yy)], fill=(238, 238, 242), width=1)
            d.text((x0 - 62, yy - 9), f"{ymax * k / 4 * 100:.0f}%", font=font(13), fill=MUTED)
        # 柱
        group_w = (x1 - x0) / len(QUAL)
        bw = min(46, group_w * 0.28)
        for qi, q in enumerate(QUAL):
            cx = x0 + group_w * qi + group_w / 2
            mo = mod.get(q, 0.0)
            ob = obs.get(q, 0) / total if total else 0.0
            h_m = (mo / ymax) * (ph - 80)
            h_o = (ob / ymax) * (ph - 80)
            d.rectangle([cx - bw - 4, base - h_o, cx - 4, base], fill=COLOR[mode])
            d.rectangle([cx + 4, base - h_m, cx + bw + 4, base], fill=GRAY)
            d.text((cx - bw - 8, base - h_o - 20), fmt_pct(ob), font=font(12), fill=COLOR[mode])
            d.text((cx + 2, base - h_m - 20), fmt_pct(mo), font=font(12), fill=MUTED)
            d.text((cx - 8, base + 8), q, font=font(20), fill=DARK)
        d.line([(x0, base), (x1, base)], fill=(90, 92, 100), width=2)
    d.text((48, Hd - 40),
           "说明：场次之间差异巨大（大众场 C 过半，富豪场 S 近四分之一）；若不分场次、只按全库件数归一，先验会严重失真。",
           font=font(15), fill=MUTED)
    p = os.path.join(OUT, "quality_dist.png")
    img.save(p)
    print("saved", p)


# ---------------- 图2 校准散点 ----------------
def calibration_chart():
    import pyodbc
    # 重算校准点（与 prob_analysis.py 口径一致）
    root_db = os.path.join(ROOT, "ZZZGG.accdb")
    COLS = ["KnownOutline", "KnownQuality", "KnownType", "KnownOutlineQuality",
            "KnownOutlineType", "KnownQualityType", "KnownAll"]
    conn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + root_db)
    cur = conn.cursor()
    meta, by_auc, by_name = {}, {}, {}
    for cid, auc, name, w, h, q, cat in cur.execute(
            "select CollectionID, AuctionId, ItemName, WidthCells, HeightCells, QualityCode, CategoryName from tbCollection"):
        cid = int(cid)
        meta[cid] = dict(name=name, w=int(w), h=int(h), q=q, cat=cat)
        by_auc[int(auc)] = cid
        by_name.setdefault(name, cid)
    prob = {}
    for m, tbl in (("common", "Probability1"), ("newrich", "Probability2"), ("rich", "Probability3")):
        prob[m] = {}
        for row in cur.execute(f"select CollectionID, {','.join(COLS)} from {tbl}"):
            prob[m][int(row[0])] = [float(x or 0.0) for x in row[1:]]
    conn.close()

    def cls(cid, cond):
        it = meta[cid]
        size = f"{it['w']}x{it['h']}"
        return [size, it["q"], it["cat"], f"{size}|{it['q']}", f"{size}|{it['cat']}",
                f"{it['q']}|{it['cat']}", f"{size}|{it['q']}|{it['cat']}"][cond]

    import glob
    from collections import Counter, defaultdict
    cnt = defaultdict(Counter)
    for path in sorted(glob.glob(os.path.join(ROOT, "data", "history", "settle-*.json"))):
        try:
            doc = json.load(open(path, encoding="utf-8"))
        except Exception:
            continue
        mode = doc.get("mode") or (doc.get("auction") or {}).get("mode")
        if mode not in prob:
            continue
        for it in doc.get("items") or []:
            cid = by_auc.get(it.get("itemId"))
            if it.get("correctedName"):
                cid = by_name.get(it["correctedName"], cid)
            if not cid or cid not in meta:
                continue
            q = it.get("correctedQuality") or it.get("quality")
            has = (bool(it.get("outlineKnown", True)), bool(q), bool(it.get("type")))
            cond = {(True, False, False): 0, (False, True, False): 1, (False, False, True): 2,
                    (True, True, False): 3, (True, False, True): 4, (False, True, True): 5,
                    (True, True, True): 6}.get(has, -1)
            if cond < 0:
                continue
            cnt[(mode, cond, cls(cid, cond))][cid] += 1

    pts = []
    for (mode, cond, c), cc in cnt.items():
        total = sum(cc.values())
        if total < 3:
            continue
        for cid, n in cc.items():
            pts.append((prob[mode][cid][cond], n / total, mode, cond))

    Wd, Hd = 1240, 760
    img = Image.new("RGB", (Wd, Hd), (255, 255, 255))
    d = ImageDraw.Draw(img)
    d.text((48, 28), "概率表校准：模型给出的类内概率 vs 历史经验频率", font=font(30), fill=DARK)
    d.text((48, 70), "每个点 = 某个 (场次, 条件列, 类) 里的一件藏品；对角线 = 完美校准", font=font(16), fill=MUTED)

    x0, y0, x1, y1 = 150, 150, 1100, 640
    d.rectangle([x0, y0, x1, y1], outline=(210, 210, 216), width=2)
    pmax = max([p for p, _, _, _ in pts] + [0.1])
    fmax = max([f for _, f, _, _ in pts] + [0.1])
    lim = max(pmax, fmax, 0.5)
    lim = 1.0 if lim > 0.6 else lim * 1.05
    d.line([(x0, y1), (x0 + (lim / lim) * (x1 - x0), y0)], fill=(210, 210, 216), width=1)
    d.line([(x0, y1 - (lim / lim) * (y1 - y0)), (x1, y0)], fill=(200, 200, 206), width=2)
    d.text((x1 - 120, y0 - 4), "y = x", font=font(15), fill=MUTED)
    for k in range(5):
        v = lim * k / 4
        sx = x0 + (v / lim) * (x1 - x0)
        sy = y1 - (v / lim) * (y1 - y0)
        d.line([(sx, y1), (sx, y1 + 6)], fill=(150, 150, 158), width=1)
        d.line([(x0 - 6, sy), (x0, sy)], fill=(150, 150, 158), width=1)
        d.text((sx - 18, y1 + 12), f"{v:.2f}", font=font(13), fill=MUTED)
        d.text((x0 - 62, sy - 8), f"{v:.2f}", font=font(13), fill=MUTED)
    d.text(((x0 + x1) / 2 - 90, y1 + 42), "模型概率 p", font=font(16), fill=DARK)
    d.text((52, y0 + 200), "经 验 频 率 f", font=font(16), fill=DARK)
    for p, f, mode, cond in pts:
        cx = x0 + (p / lim) * (x1 - x0)
        cy = y1 - (f / lim) * (y1 - y0)
        d.ellipse([cx - 4, cy - 4, cx + 4, cy + 4], fill=COLOR[mode])
    st = data["calibration"]["with_quality"]
    lf = data["calibration"].get("learned_full") or {}
    d.text((760, y0 + 20), f"样本 {st['n']} 点", font=font(18), fill=DARK)
    d.text((760, y0 + 48), f"初始先验:  ρ = {st['spearman']:.3f}   KL = {st['kl']:.1f}", font=font(17), fill=DARK)
    if lf:
        d.text((760, y0 + 76), f"学习后:    ρ = {lf['spearman']:.3f}   KL = {lf['kl']:.1f}", font=font(17), fill=(52, 108, 166))
    d.text((760, y0 + 108), "（同品质类内均分 → 初始点散落；学习把高频件拉高）", font=font(14), fill=MUTED)
    for i, m in enumerate(MODES):
        cy = y0 + 150 + i * 26
        d.rectangle([760, cy, 776, cy + 14], fill=COLOR[m])
        d.text((786, cy - 2), LABEL[m], font=font(14), fill=DARK)
    p = os.path.join(OUT, "prob_calibration.png")
    img.save(p)
    print("saved", p)


# ---------------- 图3 log-loss 与学习曲线 ----------------
def logloss_chart():
    Wd, Hd = 1240, 1000
    img = Image.new("RGB", (Wd, Hd), (255, 255, 255))
    d = ImageDraw.Draw(img)
    d.text((48, 28), "留出验证：平均 -log p（越低越好）", font=font(30), fill=DARK)
    d.text((48, 70), "按场次内时间切分：前 75% 局训练，后 25% 局测试（测试集固定）", font=font(16), fill=MUTED)

    A = data["holdout_A"]
    B = data["holdout_B"]
    # 子图1：实况
    top, ph = 130, 280
    x0, x1 = 150, 620
    base = top + ph - 40
    vals = []
    for m in MODES:
        for key in ("uniform", "prior", "learned"):
            vals.append(A[m].get(key) or 0)
    ymax = max(vals) * 1.25 or 1
    d.text((x0, top - 30), "场景 A：条件按识别结果（绝大多数品质已知）", font=font(19), fill=DARK)
    d.line([(x0, base), (x1, base)], fill=(90, 92, 100), width=2)
    labels = ["均匀", "初始先验", "学习后"]
    colors = [(190, 190, 198), (120, 150, 190), (52, 108, 166)]
    gw = (x1 - x0) / 3
    for gi, m in enumerate(MODES):
        cx = x0 + gw * gi + gw / 2
        bw = 40
        for bi, key in enumerate(("uniform", "prior", "learned")):
            v = A[m].get(key) or 0
            h = (v / ymax) * (ph - 80)
            bx = cx - bw * 1.5 + bi * bw
            d.rectangle([bx, base - h, bx + bw - 4, base], fill=colors[bi])
            d.text((bx + 8, base - h - 17), f"{v:.2f}", font=font(11), fill=MUTED)
        d.text((cx - 26, base + 8), LABEL[m], font=font(16), fill=COLOR[m])
    for bi, lab in enumerate(labels):
        cx = x0 + 30 + bi * 150
        d.rectangle([cx, top + ph + 4, cx + 14, top + ph + 18], fill=colors[bi])
        d.text((cx + 20, top + ph + 2), lab, font=font(14), fill=DARK)

    # 子图2：模拟缺品质
    x0b, x1b = 700, 1160
    d.text((x0b, top - 30), "场景 B：模拟品质未识别（去掉品质条件）", font=font(19), fill=DARK)
    base2 = base
    vals2 = [B[m].get(k) or 0 for m in MODES for k in ("uniform", "prior", "learned")]
    ymax2 = max(vals2) * 1.25 or 1
    d.line([(x0b, base2), (x1b, base2)], fill=(90, 92, 100), width=2)
    gw2 = (x1b - x0b) / 3
    for gi, m in enumerate(MODES):
        cx = x0b + gw2 * gi + gw2 / 2
        bw = 34
        for bi, key in enumerate(("uniform", "prior", "learned")):
            v = B[m].get(key) or 0
            h = (v / ymax2) * (ph - 80)
            bx = cx - bw * 1.5 + bi * bw
            d.rectangle([bx, base2 - h, bx + bw - 4, base2], fill=colors[bi])
            d.text((bx + 4, base2 - h - 17), f"{v:.2f}", font=font(11), fill=MUTED)
        d.text((cx - 26, base2 + 8), LABEL[m], font=font(16), fill=COLOR[m])

    # 学习曲线
    cy0 = 490
    d.text((150, cy0 - 30), "学习曲线：训练局数 → 测试 log-loss（场景 A）", font=font(19), fill=DARK)
    cx0, cx1 = 150, 1100
    cyb = cy0 + 320
    curve = data["curve"]
    ks = sorted(int(k) for k in curve)
    ys = [curve[str(k)][m] for k in ks for m in MODES if curve[str(k)][m] is not None]
    ymin, ymaxc = min(ys) - 0.05, max(ys) + 0.05
    d.rectangle([cx0, cy0, cx1, cyb], outline=(222, 222, 228), width=1)
    for k in range(5):
        v = ymin + (ymaxc - ymin) * k / 4
        yy = cyb - ((v - ymin) / (ymaxc - ymin)) * (cyb - cy0)
        d.line([(cx0, yy), (cx1, yy)], fill=(240, 240, 244), width=1)
        d.text((cx0 - 54, yy - 8), f"{v:.2f}", font=font(13), fill=MUTED)
    for m in MODES:
        pts = []
        for k in ks:
            v = curve[str(k)][m]
            if v is None:
                continue
            xx = cx0 + (k / max(ks)) * (cx1 - cx0)
            yy = cyb - ((v - ymin) / (ymaxc - ymin)) * (cyb - cy0)
            pts.append((xx, yy))
        if len(pts) > 1:
            d.line(pts, fill=COLOR[m], width=3, joint="curve")
    for i, m in enumerate(MODES):
        py = cy0 + 4 + i * 20
        d.rectangle([cx1 - 190, py, cx1 - 174, py + 12], fill=COLOR[m])
        d.text((cx1 - 166, py - 4), LABEL[m], font=font(13), fill=DARK)
    for k in ks[::2]:
        xx = cx0 + (k / max(ks)) * (cx1 - cx0)
        d.text((xx - 10, cyb + 6), str(k), font=font(12), fill=MUTED)
    d.text((cx0 - 80, cy0 + 140), "log-loss", font=font(12), fill=MUTED)

    p = os.path.join(OUT, "prob_logloss.png")
    img.save(p)
    print("saved", p)


# ---------------- 图4 偏差最大的类 ----------------
def deviation_chart():
    rows = data.get("class_kl") or []
    rows = rows[:12]
    COND = {1: "仅品质", 3: "尺寸+品质", 5: "品质+类型", 6: "全部已知"}
    Wd = 1240
    Hd = 120 + len(rows) * 46 + 60
    img = Image.new("RGB", (Wd, Hd), (255, 255, 255))
    d = ImageDraw.Draw(img)
    d.text((48, 28), "初始先验偏差最大的类（按 KL×件数）", font=font(30), fill=DARK)
    d.text((48, 70), "同一尺寸/品质类内，模型给的是均分，实测里少数件反复出现 —— 这正是学习修正要补的部分",
           font=font(16), fill=MUTED)
    x0, x1 = 520, Wd - 90
    vmax = max([r["kl"] * r["n"] for r in rows] + [1])
    for i, r in enumerate(rows):
        y0 = 110 + i * 46
        lab = f"{LABEL[r['mode']]} {COND.get(r['cond'], str(r['cond']))} {r['cls']}  n={r['n']}/{r['members']}件"
        d.text((48, y0 + 10), lab, font=font(15), fill=DARK)
        w = (r["kl"] * r["n"] / vmax) * (x1 - x0)
        d.rectangle([x0, y0 + 6, x0 + max(2, w), y0 + 32], fill=COLOR[r["mode"]])
        d.text((x0 + w + 8, y0 + 10), f"{r['kl'] * r['n']:.0f}", font=font(14), fill=MUTED)
    d.text((48, Hd - 44), "KL×件数 = 该类对总拟合误差的贡献；n = 这类在历史里出现的件数，池 = 类内可选藏品数。",
           font=font(14), fill=MUTED)
    p = os.path.join(OUT, "prob_deviation.png")
    img.save(p)
    print("saved", p)


if __name__ == "__main__":
    quality_chart()
    calibration_chart()
    logloss_chart()
    deviation_chart()
