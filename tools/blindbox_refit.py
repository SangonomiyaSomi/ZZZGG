"""用全部历史结算重拟合「整箱 = 识别基准价 × 场次 K」，并检查分布形状。

用法: python tools/blindbox_refit.py
"""
import glob
import json
import math
import os
import statistics as st

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")

conn = pyodbc.connect(
    "Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = conn.cursor()
items = {}
for auc, name, width, height, value in cur.execute(
        "select AuctionId, ItemName, WidthCells, HeightCells, ItemValue from tbCollection"):
    items[int(auc)] = (name, int(width), int(height), float(value))
by_name = {}
for auc, (name, w, h, v) in items.items():
    by_name.setdefault(name, (auc, w, h, v))


def base_value(entry):
    """一块藏品的数据库基准价：优先 itemId，其次修正名/名字。"""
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
    zs = sum(1 for e in doc.get("items") or []
             if base_value(e) >= 1_000_000)
    rows.append(dict(stem=os.path.basename(path)[:-5], mode=mode, box=float(box),
                     sum=total, ratio=float(box) / total, zs=zs))

print(f"局数 {len(rows)}")
for mode in ("common", "newrich", "rich"):
    sub = [r for r in rows if r["mode"] == mode]
    if not sub:
        continue
    boxes = sorted(r["box"] for r in sub)
    ratios = [r["ratio"] for r in sub]
    logs = [math.log(r) for r in ratios]
    k = st.median(ratios)
    sigma = st.pstdev(logs)
    print(f"\n{mode}: n={len(sub)}")
    print(f"  箱值 min={boxes[0]:,.0f} p50={st.median(boxes):,.0f} max={boxes[-1]:,.0f}")
    print(f"  ratio min={min(ratios):.2f} p50={k:.2f} max={max(ratios):.2f}")
    print(f"  K={k:.3f}  sigma={sigma:.3f}  => P10=x{math.exp(-1.2816 * sigma):.2f} "
          f"P90=x{math.exp(1.2816 * sigma):.2f}")
    print(f"  含>=100万件的局: {[r['stem'] + ':' + str(r['zs']) for r in sub if r['zs']]}")
    # 用「基准价 × K」预测，看留一误差
    errs = []
    for r in sub:
        rest = [x["ratio"] for x in sub if x is not r]
        kk = st.median(rest) if rest else k
        pred = r["sum"] * kk
        errs.append(abs(pred - r["box"]) / r["box"])
    print(f"  留一法中位相对误差 {st.median(errs) * 100:.1f}%")

# 基准价与箱值的相关性
def corr(xs, ys):
    n = len(xs)
    mx, my = sum(xs) / n, sum(ys) / n
    num = sum((x - mx) * (y - my) for x, y in zip(xs, ys))
    dx = math.sqrt(sum((x - mx) ** 2 for x in xs))
    dy = math.sqrt(sum((y - my) ** 2 for y in ys))
    return num / (dx * dy) if dx and dy else 0.0


print("\n基准价 vs 箱值 相关性：")
for mode in ("common", "newrich", "rich"):
    sub = [r for r in rows if r["mode"] == mode]
    if len(sub) < 3:
        continue
    print(f"  {mode}: r={corr([r['sum'] for r in sub], [r['box'] for r in sub]):.3f}  "
          f"log r={corr([math.log(r['sum']) for r in sub], [math.log(r['box']) for r in sub]):.3f}")
