"""用历史结算验证三种条件概率先验：均分 / 反价值 / 实战修正后。

对每一局、每个认出身份的格子，取该格的条件（轮廓/品质/类型是否已知），
在对应类（同品质/同尺寸/同类型的组合）里找该藏品的初始概率 p0，然后：
  1) 先验本身的解释力：-log p0 均值（越低越好）；
  2) 留一法 Dirichlet 修正后的解释力：用「除本局外」的同场次同条件观测修正；
  3) 校准：按实际出现频率分桶，看预测概率是否贴近实际。

用法: python tools/validate_probability.py
"""
import glob
import json
import math
import os
from collections import Counter, defaultdict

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
W = 20.0  # 与 ImportPipeline.PriorWeight 一致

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
    box = doc.get("boxValue")
    auction = doc.get("auction") or {}
    mode = auction.get("mode")
    if not box or not mode:
        continue
    cells = {}
    for cell in auction.get("cells") or []:
        cells[(cell.get("col"), cell.get("row"))] = cell
    obs = []
    for it in doc.get("items") or []:
        cid = it.get("itemId")
        name = (it.get("correctedName") or it.get("itemName") or "").strip().rstrip("?")
        item = by_cid.get(cid) if cid in by_cid else by_name.get(name)
        if item is None:
            continue
        cell = cells.get((it.get("col"), it.get("row")))
        if cell is None:
            continue
        col = cond_col(bool(cell.get("outlineKnown")), cell.get("quality") is not None,
                       cell.get("type") is not None)
        if col is None:
            continue
        obs.append((col, item["cid"]))
    rounds.append(dict(stem=os.path.basename(path)[:-5], mode=mode, obs=obs))

obs_all = [o for r in rounds for o in r["obs"]]
print("rounds", len(rounds), "observations", len(obs_all))
print("条件分布:", dict(Counter(col for col, _ in obs_all)))

# ---------- 先验函数 ----------
def p_uniform(col, cid):
    return 1.0 / len(members[col][KEYFN[col](by_cid[cid])])

def p_linear(col, cid):
    it = by_cid[cid]
    cls = members[col][KEYFN[col](it)]
    s = sum(x["v"] for x in cls)
    if len(cls) <= 1 or s <= 0:
        return 1.0
    raw = sum((s - x["v"]) / s for x in cls)
    return ((s - it["v"]) / s) / raw

def p_power(col, cid, expo=0.75):
    it = by_cid[cid]
    cls = members[col][KEYFN[col](it)]
    raw = sum(1.0 / math.pow(max(0.0, x["v"]) + 1.0, expo) for x in cls)
    return (1.0 / math.pow(max(0.0, it["v"]) + 1.0, expo)) / raw

def logloss(prior_fn):
    tot = 0.0
    for col, cid in obs_all:
        tot -= math.log(max(prior_fn(col, cid), 1e-9))
    return tot / len(obs_all)

print("\n== 先验本身（-log p，越小越好）==")
for name, fn in (("均分 1/N", p_uniform), ("反价值 (S-v)/S", p_linear),
                 ("反价值幂 0.75", lambda col, cid: p_power(col, cid, 0.75)),
                 ("反价值幂 1.0", lambda col, cid: p_power(col, cid, 1.0))):
    print(f"  {name:18s} {logloss(fn):.4f}")

# ---------- 留一法 Dirichlet ----------
group_counts = defaultdict(Counter)
row_counts = []
for r in rounds:
    rc = Counter()
    for col, cid in r["obs"]:
        key = KEYFN[col](by_cid[cid])
        group_counts[(r["mode"], col, key)][cid] += 1
        rc[(col, key, cid)] += 1
    row_counts.append(rc)

def posterior_loss(prior_fn):
    tot = 0.0
    for ri, r in enumerate(rounds):
        own = row_counts[ri]
        for col, cid in r["obs"]:
            it = by_cid[cid]
            key = KEYFN[col](it)
            base = group_counts[(r["mode"], col, key)]
            cls = members[col][key]
            hits = {x["cid"]: base.get(x["cid"], 0) - own.get((col, key, x["cid"]), 0)
                    for x in cls}
            nsum = sum(hits.values())
            p = (prior_fn(col, cid) * W + hits.get(cid, 0)) / (W + nsum)
            tot -= math.log(max(p, 1e-9))
    return tot / len(obs_all)

print("\n== 留一法修正后（-log p）==")
for name, fn in (("从均分修正", p_uniform), ("从反价值修正", p_linear)):
    print(f"  {name:18s} {posterior_loss(fn):.4f}")

# ---------- 校准 ----------
print("\n== 校准：同场次同条件的类内实际频率 vs 先验预测 ==")
class_obs = defaultdict(Counter)
for r in rounds:
    for col, cid in r["obs"]:
        class_obs[(r["mode"], col, KEYFN[col](by_cid[cid]))][cid] += 1

for name, fn in (("均分", p_uniform), ("反价值", p_linear)):
    print(f"\n  [{name}]")
    buckets = defaultdict(lambda: [0, 0.0])
    for (mode, col, key), counts in class_obs.items():
        n = sum(counts.values())
        if n < 5:
            continue
        for it in members[col][key]:
            actual = counts.get(it["cid"], 0) / n
            pred = fn(col, it["cid"])
            b = min(9, int(actual * 10))
            buckets[b][0] += 1
            buckets[b][1] += pred
    print("    实际频率桶   件数   平均预测")
    for b in sorted(buckets):
        k, s = buckets[b]
        print(f"    {b*10:2d}%-{b*10+9:2d}%  {k:5d}   {s/k*100:5.1f}%")
