"""比较「全局 P(品质|场次)」与「类内 P(品质|场次,类)」在缺品质场景下的效果。

场景：格子只识别出尺寸/类型（条件列不含品质），要猜是哪件。
  uniform : 类内均分
  global  : 按 P(品质|场次) 分配（旧 seed 的做法）
  class   : 按 P(品质|场次, 该类) 分配（新 seed，读 Probability1/2/3）
  class+l : class + 自适应 W + 跨场次迁移（即学习后的效果）

用法: python tools/tune_quality.py
"""
import glob
import json
import math
import os
import statistics as st
from collections import Counter, defaultdict

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")
COLS = ["KnownOutline", "KnownQuality", "KnownType", "KnownOutlineQuality",
        "KnownOutlineType", "KnownQualityType", "KnownAll"]
MODES = ["common", "newrich", "rich"]
TABLE = {"common": "Probability1", "newrich": "Probability2", "rich": "Probability3"}

cn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = cn.cursor()
meta, by_auc, by_name = {}, {}, {}
for cid, auc, name, w, h, q, cat in cur.execute(
        "select CollectionID, AuctionId, ItemName, WidthCells, HeightCells, QualityCode, CategoryName from tbCollection"):
    cid = int(cid)
    meta[cid] = dict(w=int(w), h=int(h), q=q, cat=cat)
    by_auc[int(auc)] = cid
    by_name.setdefault(name, cid)
prob = {m: {} for m in MODES}
for m, tbl in TABLE.items():
    for row in cur.execute(f"select CollectionID, {','.join(COLS)} from {tbl}"):
        prob[m][int(row[0])] = [float(x or 0.0) for x in row[1:]]
cn.close()


def cls(cid, cond):
    it = meta[cid]
    size = f"{it['w']}x{it['h']}"
    return [size, it["q"], it["cat"], f"{size}|{it['q']}", f"{size}|{it['cat']}",
            f"{it['q']}|{it['cat']}", f"{size}|{it['q']}|{it['cat']}"][cond]


def members(mode, cond, c):
    return [cid for cid in prob[mode] if cls(cid, cond) == c]


COND = {(True, False, False): 0, (False, True, False): 1, (False, False, True): 2,
        (True, True, False): 3, (True, False, True): 4, (False, True, True): 5,
        (True, True, True): 6}
rounds = []
qdist = defaultdict(Counter)
for path in sorted(glob.glob(os.path.join(ROOT, "data", "history", "settle-*.json"))):
    try:
        doc = json.load(open(path, encoding="utf-8"))
    except Exception:
        continue
    mode = doc.get("mode") or (doc.get("auction") or {}).get("mode")
    if mode not in MODES:
        continue
    obs = []
    for it in doc.get("items") or []:
        cid = by_auc.get(it.get("itemId"))
        if it.get("correctedName"):
            cid = by_name.get(it["correctedName"], cid)
        if not cid or cid not in meta:
            continue
        q = it.get("correctedQuality") or it.get("quality")
        qdist[mode][q or "?"] += 1
        has = (bool(it.get("outlineKnown", True)), bool(q), bool(it.get("type")))
        c = COND.get((has[0], False, has[2]), -1)  # 去掉品质
        if c >= 0:
            obs.append(dict(cid=cid, cond=c))
    rounds.append(dict(ts=doc.get("exportedAt") or "", mode=mode, obs=obs))
rounds.sort(key=lambda r: r["ts"])

gdist = {}
for m in MODES:
    tot = sum(qdist[m].values()) or 1
    gdist[m] = {q: qdist[m][q] / tot for q in "CBAZS"}

splits = {}
for m in MODES:
    rs = [r for r in rounds if r["mode"] == m]
    k = max(1, int(len(rs) * 0.75))
    splits[m] = (rs[:k], rs[k:])
train = [r for m in MODES for r in splits[m][0]]
test = [r for m in MODES for r in splits[m][1]]

self_cnt = defaultdict(Counter)
for r in train:
    for o in r["obs"]:
        self_cnt[(r["mode"], o["cond"], cls(o["cid"], o["cond"]))][o["cid"]] += 1
other_cnt = {}
for m in MODES:
    c = defaultdict(Counter)
    for r in train:
        if r["mode"] == m:
            continue
        for o in r["obs"]:
            c[(o["cond"], cls(o["cid"], o["cond"]))][o["cid"]] += 1
    other_cnt[m] = c


def p_global(mode, cond, c, cid):
    ms = members(mode, cond, c)
    den = sum(gdist[mode].get(meta[g]["q"], 0.0) for g in ms)
    return gdist[mode].get(meta[cid]["q"], 0.0) / den if den > 0 else 1.0 / len(ms)


def p_class(mode, cond, c, cid):
    return prob[mode][cid][cond]


def p_class_learn(mode, cond, c, cid, gamma=0.7):
    pool = members(mode, cond, c)
    w = max(6.0, min(24.0, 0.5 * len(pool)))
    p0 = prob[mode][cid][cond]
    oc = other_cnt[mode].get((cond, c))
    if oc:
        tot = sum(oc.values())
        p0 = (1 - gamma) * p0 + gamma * oc.get(cid, 0) / tot
    hit = self_cnt.get((mode, cond, c), {}).get(cid, 0)
    obs = sum(self_cnt.get((mode, cond, c), {}).values())
    return (p0 * w + hit) / (w + obs)


def run(fn):
    acc = defaultdict(list)
    for r in test:
        for o in r["obs"]:
            c = cls(o["cid"], o["cond"])
            p = fn(r["mode"], o["cond"], c, o["cid"])
            acc[r["mode"]].append(-math.log(max(p, 1e-9)))
    return {m: st.mean(acc[m]) if acc[m] else float("nan") for m in MODES}


print("缺品质场景 log-loss（越低越好）")
for name, fn in [("uniform", lambda m, c, k, i: 1.0 / len(members(m, c, k))),
                 ("global", p_global),
                 ("class", p_class),
                 ("class+learn", p_class_learn)]:
    out = run(fn)
    print(f"{name:12s} " + "  ".join(f"{m}={out[m]:.4f}" for m in MODES) +
          f"  all={st.mean([v for v in out.values() if not math.isnan(v)]):.4f}")
