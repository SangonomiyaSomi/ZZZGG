"""补充验证：分条件/分场次的先验解释力，以及「类内价值-频率」的弹性。

用法: python tools/validate_probability2.py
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
    rounds.append(dict(mode=mode, obs=obs))

def p_uniform(col, cid):
    return 1.0 / len(members[col][KEYFN[col](by_cid[cid])])

def p_linear(col, cid):
    it = by_cid[cid]
    cls = members[col][KEYFN[col](it)]
    s = sum(x["v"] for x in cls)
    if len(cls) <= 1 or s <= 0:
        return 1.0
    return ((s - it["v"]) / s) / sum((s - x["v"]) / s for x in cls)

print("== 分条件 -log p（均分 / 反价值）==")
for col in COLS:
    obs = [(c2, cid) for r in rounds for c2, cid in r["obs"] if c2 == col]
    if not obs:
        continue
    lu = sum(-math.log(max(p_uniform(c2, cid), 1e-9)) for c2, cid in obs) / len(obs)
    ll = sum(-math.log(max(p_linear(c2, cid), 1e-9)) for c2, cid in obs) / len(obs)
    print(f"  {col:22s} n={len(obs):4d}  均分 {lu:.4f}  反价值 {ll:.4f}  差 {ll-lu:+.4f}")

print("\n== 分场次 -log p ==")
for mode in ("common", "newrich", "rich"):
    obs = [(c2, cid) for r in rounds if r["mode"] == mode for c2, cid in r["obs"]]
    if not obs:
        continue
    lu = sum(-math.log(max(p_uniform(c2, cid), 1e-9)) for c2, cid in obs) / len(obs)
    ll = sum(-math.log(max(p_linear(c2, cid), 1e-9)) for c2, cid in obs) / len(obs)
    print(f"  {mode:9s} n={len(obs):4d}  均分 {lu:.4f}  反价值 {ll:.4f}  差 {ll-lu:+.4f}")

# 类内价值-频率弹性：log(后验频率) ~ b * log(价值)
print("\n== 类内弹性 b（>0 说明贵的更常见，<0 说明便宜的更常见）==")
class_obs = defaultdict(Counter)
for r in rounds:
    for col, cid in r["obs"]:
        class_obs[(r["mode"], col, KEYFN[col](by_cid[cid]))][cid] += 1
xs, ys = [], []
for (mode, col, key), counts in class_obs.items():
    n = sum(counts.values())
    cls = members[col][key]
    if n < 10 or len(cls) < 3:
        continue
    logs = []
    for it in cls:
        f = (counts.get(it["cid"], 0) + 1) / (n + len(cls))
        logs.append((math.log(max(it["v"], 1.0)), math.log(f)))
    mx = sum(a for a, _ in logs) / len(logs)
    my = sum(b for _, b in logs) / len(logs)
    num = sum((a - mx) * (b - my) for a, b in logs)
    den = sum((a - mx) ** 2 for a, _ in logs)
    if den > 1e-9:
        xs.append(num / den)
        ys.append(n)

if xs:
    w = sum(ys)
    b = sum(x * n for x, n in zip(xs, ys)) / w
    print(f"  加权斜率 b = {b:+.3f}（样本权重 {w}；共 {len(xs)} 个类）")
    print(f"  逐类斜率中位 = {sorted(xs)[len(xs)//2]:+.3f}")
