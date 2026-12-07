"""调参实验：学习强度 W 与跨场次迁移 γ 对留出 log-loss 的影响。

只做模拟（不改数据库）。用与 prob_analysis.py 相同的口径：
  每场次内按时间前 75% 训练 / 后 25% 测试。

候选：
  fixed20    : p = (p0*20 + hit) / (20 + n)                 （现状）
  adapt      : W = clamp(0.5*池大小, 6, 24)
  adapt+m03  : 先验按 γ=0.3 混入「其他场次同类件的训练频率」
  adapt+m05  : γ=0.5

用法: python tools/tune_learning.py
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
W_FIXED = 20.0

conn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = conn.cursor()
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
conn.close()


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
        has = (bool(it.get("outlineKnown", True)), bool(q), bool(it.get("type")))
        c = COND.get(has, -1)
        if c >= 0:
            obs.append(dict(cid=cid, cond=c))
    rounds.append(dict(ts=doc.get("exportedAt") or "", mode=mode, obs=obs))
rounds.sort(key=lambda r: r["ts"])

splits = {}
for m in MODES:
    rs = [r for r in rounds if r["mode"] == m]
    k = max(1, int(len(rs) * 0.75))
    splits[m] = (rs[:k], rs[k:])
train = [r for m in MODES for r in splits[m][0]]
test = [r for m in MODES for r in splits[m][1]]

# 本场次计数 + 其他场次计数（用于迁移）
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


def p_learn(mode, cond, c, cid, gamma):
    pool = members(mode, cond, c)
    n_pool = len(pool)
    w = max(6.0, min(24.0, 0.5 * n_pool))
    p0 = prob[mode][cid][cond]
    if gamma > 0:
        oc = other_cnt[mode].get((cond, c))
        if oc:
            tot = sum(oc.values())
            other_p = {m2: oc.get(m2, 0) / tot for m2 in pool}
        else:
            other_p = {m2: 1.0 / n_pool for m2 in pool}
        p0 = (1 - gamma) * p0 + gamma * min(other_p.get(cid, 0.0), 1.0)
    hit = self_cnt.get((mode, cond, c), {}).get(cid, 0)
    obs = sum(self_cnt.get((mode, cond, c), {}).values())
    return (p0 * w + hit) / (w + obs)


def run(name, gamma):
    acc = defaultdict(list)
    for r in test:
        for o in r["obs"]:
            c = cls(o["cid"], o["cond"])
            if name == "fixed20":
                p = (prob[r["mode"]][o["cid"]][o["cond"]] * W_FIXED + self_cnt.get((r["mode"], o["cond"], c), {}).get(o["cid"], 0)) / (
                    W_FIXED + sum(self_cnt.get((r["mode"], o["cond"], c), {}).values()))
            else:
                p = p_learn(r["mode"], o["cond"], c, o["cid"], gamma)
            acc[r["mode"]].append(-math.log(max(p, 1e-9)))
    out = {m: st.mean(acc[m]) if acc[m] else float("nan") for m in MODES}
    print(f"{name:10s} " + "  ".join(f"{m}={out[m]:.4f}" for m in MODES) +
          f"  all={st.mean([v for v in out.values() if not math.isnan(v)]):.4f}")
    return out


print("留出集 log-loss（越低越好）")
run("fixed20", 0)
run("adapt", 0)
run("adapt+m03", 0.3)
run("adapt+m05", 0.5)
run("adapt+m07", 0.7)
run("adapt+m08", 0.8)
run("adapt+m10", 1.0)
