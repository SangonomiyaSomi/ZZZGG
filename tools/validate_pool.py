"""验证「单格候选池」层面该用什么先验（复刻 Valuation.FilterCandidates）。

候选池：同品质 → 再加同尺寸/同类型；某级为空就逐级放宽（与产品一致）。
比较 均分 / 反价值线性 / 幂 0.75 / 幂 0.5 / 实际观测频率 的 -log p。

用法: python tools/validate_pool.py
"""
import glob
import json
import math
import os
from collections import Counter, defaultdict

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")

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

def pool_for(q, w, h, cat):
    strict = [i for i in items if i["q"] == q and (cat is None or i["cat"] == cat)
              and (w is None or (i["w"] == w and i["h"] == h))]
    if strict:
        return strict
    loose_size = [i for i in items if i["q"] == q and (cat is None or i["cat"] == cat)]
    if loose_size:
        return loose_size
    loose_type = [i for i in items if i["q"] == q]
    return loose_type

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
        q = cell.get("quality")
        if not q:
            continue
        w = item["w"] if cell.get("outlineKnown") else None
        h = item["h"] if cell.get("outlineKnown") else None
        cat = cell.get("type")
        obs.append((q, w, h, cat, item["cid"]))
    rounds.append(obs)

def weights(pool, mode):
    if mode == "uniform":
        return [1.0 / len(pool)] * len(pool)
    if mode == "linear":
        s = sum(i["v"] for i in pool)
        if s <= 0:
            return [1.0 / len(pool)] * len(pool)
        raw = [(s - i["v"]) / s for i in pool]
        t = sum(raw)
        return [x / t for x in raw]
    expo = 0.75 if mode == "pow75" else 0.5
    raw = [1.0 / math.pow(max(0.0, i["v"]) + 1.0, expo) for i in pool]
    t = sum(raw)
    return [x / t for x in raw]

names = ["uniform", "linear", "pow75", "pow5"]
loss = {n: 0.0 for n in names}
count = 0
skipped = 0
by_pool_size = Counter()
for obs in rounds:
    for q, w, h, cat, cid in obs:
        pool = pool_for(q, w, h, cat)
        idx = next((k for k, i in enumerate(pool) if i["cid"] == cid), -1)
        if idx < 0:
            skipped += 1
            continue
        by_pool_size[len(pool)] += 1
        for n in names:
            arr = weights(pool, n)
            loss[n] -= math.log(max(arr[idx], 1e-9))
        count += 1

print("observations with quality:", count, "skipped(mismatch):", skipped)
print("候选池大小分布（前 10）:", by_pool_size.most_common(10))
print("\n== 候选池先验 -log p（越小越好）==")
for n in names:
    print(f"  {n:8s} {loss[n]/count:.4f}")
