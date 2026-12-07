"""拟合「反价值」先验的收缩系数 α：p_i ∝ (1-α) + α·(S-v_i)/mean(S-v)。

α=0 是均分，α=1 是纯反价值线性。用历史观测的 -log p 选最优点。

用法: python tools/fit_prior_alpha.py
"""
import glob
import json
import math
import os
from collections import defaultdict

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")
COLS = ["KnownOutline", "KnownQuality", "KnownType", "KnownOutlineQuality",
        "KnownOutlineType", "KnownQualityType", "KnownAll"]
KEYFN = {
    "KnownOutline": lambda i: (i["w"], i["h"]),
    "KnownQuality": lambda i: (i["q"],),
    "KnownType": lambda i: (i["cat"],),
    "KnownOutlineQuality": lambda i: (i["w"], i["h"], i["q"]),
    "KnownOutlineType": lambda i: (i["w"], i["h"], i["cat"]),
    "KnownQualityType": lambda i: (i["q"], i["cat"]),
    "KnownAll": lambda i: (i["w"], i["h"], i["q"], i["cat"]),
}

cn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
c = cn.cursor()
rows = c.execute("select CollectionID,AuctionId,ItemName,ItemValue,WidthCells,HeightCells,"
                 "QualityCode,CategoryName from tbCollection").fetchall()
items = [dict(cid=r[0], aid=r[1], name=r[2], v=float(r[3]), w=int(r[4]), h=int(r[5]),
              q=r[6], cat=r[7]) for r in rows]
by_cid = {i["cid"]: i for i in items}
by_name = {}
for i in items:
    by_name.setdefault(i["name"], i)
members = {}
for col in COLS:
    g = defaultdict(list)
    for it in items:
        g[KEYFN[col](it)].append(it)
    members[col] = g

def cond_col(outline, quality, type_):
    if outline and quality and type_:
        return "KnownAll"
    if outline and quality:
        return "KnownOutlineQuality"
    if outline and type_:
        return "KnownOutlineType"
    if quality and type_:
        return "KnownQualityType"
    if outline:
        return "KnownOutline"
    if quality:
        return "KnownQuality"
    if type_:
        return "KnownType"
    return None

rounds = []
for path in sorted(glob.glob(os.path.join(ROOT, "data", "history", "settle-*.json"))):
    try:
        doc = json.load(open(path, encoding="utf-8"))
    except Exception:
        continue
    auction = doc.get("auction") or {}
    mode = auction.get("mode")
    if not doc.get("boxValue") or not mode:
        continue
    cells = {(x.get("col"), x.get("row")): x for x in auction.get("cells") or []}
    obs = []
    for it in doc.get("items") or []:
        cid = it.get("itemId")
        name = (it.get("correctedName") or it.get("itemName") or "").strip().rstrip("?")
        item = by_cid.get(cid) if cid in by_cid else by_name.get(name)
        cell = cells.get((it.get("col"), it.get("row")))
        if item is None or cell is None:
            continue
        col = cond_col(bool(cell.get("outlineKnown")), cell.get("quality") is not None,
                       cell.get("type") is not None)
        if col:
            obs.append((col, item["cid"]))
    rounds.append(obs)

def prob(col, cid, alpha):
    it = by_cid[cid]
    cls = members[col][KEYFN[col](it)]
    n = len(cls)
    s = sum(x["v"] for x in cls)
    if n <= 1 or s <= 0:
        return 1.0
    tot = s * (n - 1.0)          # 反价值项之和 = N-1（归一化后的分母）
    base = (1.0 - alpha) / n     # 均分项
    raw = [base + alpha * (s - x["v"]) / tot for x in cls]
    t = sum(raw)
    idx = cls.index(it)
    return raw[idx] / t

def loss(alpha):
    tot = 0.0
    n = 0
    for obs in rounds:
        for col, cid in obs:
            tot -= math.log(max(prob(col, cid, alpha), 1e-9))
            n += 1
    return tot / n

print("alpha    -log p")
best = None
for k in range(0, 21):
    a = k / 20.0
    v = loss(a)
    print(f"  {a:.2f}   {v:.4f}")
    if best is None or v < best[1]:
        best = (a, v)
print("best", best)
