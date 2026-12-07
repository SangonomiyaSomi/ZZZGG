"""概率表与历史结算的拟合分析。

评估三层：
  1. 初始先验（数据库里的 Probability1/2/3，含场次品质先验）vs 历史经验频率
  2. 学习修正后的概率（用同一批历史做 Dirichlet 更新）vs 历史
  3. 按场次内时间留出：前 75% 局训练 → 后 25% 局测试，比较 均匀 / 初始先验 / 学习后 的 log-loss
     - 场景 A（实际）：条件按识别结果（绝大多数格子品质已知）
     - 场景 B（模拟缺品质）：把品质从条件里去掉，检验「场次品质先验」本身有没有用

输出:
  docs/images/quality_dist.png      品质概率分布（分场次，模型 vs 实测）
  docs/images/prob_calibration.png  模型概率 vs 经验频率
  docs/images/prob_logloss.png      留出 log-loss 与学习曲线
  data/prob_analysis.json           供文档引用的数字

用法: python tools/prob_analysis.py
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
QUALITIES = ["C", "B", "A", "S", "Z"]
W = 20.0

conn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = conn.cursor()

meta, by_auc, by_name = {}, {}, {}
for cid, auc, name, w, h, q, cat, val in cur.execute(
        "select CollectionID, AuctionId, ItemName, WidthCells, HeightCells, QualityCode, "
        "CategoryName, ItemValue from tbCollection"):
    cid = int(cid)
    meta[cid] = dict(auc=int(auc), name=name, w=int(w), h=int(h), q=q, cat=cat, val=float(val))
    by_auc[int(auc)] = cid
    by_name.setdefault(name, cid)

prob = {m: {} for m in MODES}
for m, tbl in TABLE.items():
    for row in cur.execute(f"select CollectionID, {','.join(COLS)} from {tbl}"):
        prob[m][int(row[0])] = [float(x or 0.0) for x in row[1:]]
conn.close()


def class_key(cid, cond):
    it = meta[cid]
    size = f"{it['w']}x{it['h']}"
    return [size, it["q"], it["cat"], f"{size}|{it['q']}",
            f"{size}|{it['cat']}", f"{it['q']}|{it['cat']}",
            f"{size}|{it['q']}|{it['cat']}"][cond]


def members_of(mode, cond, cls):
    return [cid for cid in prob[mode] if class_key(cid, cond) == cls]


# ---------- 历史观测 ----------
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
    if not mode or mode not in MODES:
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
        cond = COND.get(has, -1)
        if cond < 0:
            continue
        # 去掉品质后的条件（模拟「品质没识别出来」）
        cond_wo = COND.get((has[0], False, has[2]), -1)
        obs.append(dict(cid=cid, cond=cond, cond_wo=cond_wo))
    rounds.append(dict(ts=doc.get("exportedAt") or "", mode=mode, obs=obs))
rounds.sort(key=lambda r: r["ts"])
print(f"局数={len(rounds)} 观测件={sum(len(r['obs']) for r in rounds)}")

# ---------- 1. 品质分布 ----------
qdist_obs = defaultdict(Counter)
for r in rounds:
    for o in r["obs"]:
        qdist_obs[r["mode"]][meta[o["cid"]]["q"]] += 1

def qdist_from_table(mode):
    out = Counter()
    groups = defaultdict(list)
    for cid in prob[mode]:
        groups[class_key(cid, 0)].append(cid)
    for cids in groups.values():
        for cid in cids:
            out[meta[cid]["q"]] += prob[mode][cid][0]
    total = sum(out.values()) or 1
    return {q: out[q] / total for q in QUALITIES}

qdist_model = {m: qdist_from_table(m) for m in MODES}

# ---------- 2. 校准 ----------
full = defaultdict(Counter)
for r in rounds:
    for o in r["obs"]:
        full[(r["mode"], o["cond"], class_key(o["cid"], o["cond"]))][o["cid"]] += 1

def spearman(pairs):
    if len(pairs) < 3:
        return 0.0
    n = len(pairs)
    rx = [0] * n
    ry = [0] * n
    for rank, i in enumerate(sorted(range(n), key=lambda i: pairs[i][0])):
        rx[i] = rank
    for rank, i in enumerate(sorted(range(n), key=lambda i: pairs[i][1])):
        ry[i] = rank
    mx, my = st.mean(rx), st.mean(ry)
    num = sum((a - mx) * (b - my) for a, b in zip(rx, ry))
    den = math.sqrt(sum((a - mx) ** 2 for a in rx) * sum((b - my) ** 2 for b in ry))
    return num / den if den else 0.0

def calib_stats(conds):
    pairs = []
    kl = 0.0
    for (mode, cond, cls), c in full.items():
        if cond not in conds:
            continue
        total = sum(c.values())
        if total < 3:
            continue
        for cid, n in c.items():
            f = n / total
            p = max(prob[mode].get(cid, [0] * 7)[cond], 1e-9)
            pairs.append((p, f))
            kl += f * math.log(f / p)
    return dict(n=len(pairs), spearman=spearman(pairs), kl=kl)

calib = dict(with_quality=calib_stats({1, 3, 5, 6}), without_quality=calib_stats({0, 2, 4}))
print("校准(含品质列):", calib["with_quality"])
print("校准(不含品质列):", calib["without_quality"])

# 类内偏差排行（KL 贡献）
class_kl = []
for (mode, cond, cls), c in full.items():
    if cond not in (1, 3, 5, 6):
        continue
    total = sum(c.values())
    if total < 5:
        continue
    klc = 0.0
    for cid, n in c.items():
        f = n / total
        p = max(prob[mode].get(cid, [0] * 7)[cond], 1e-9)
        klc += f * math.log(f / p)
    class_kl.append(dict(mode=mode, cond=cond, cls=cls, n=total, kl=klc,
                         members=len(members_of(mode, cond, cls))))
class_kl.sort(key=lambda x: -x["kl"] * x["n"])
print("偏差最大的类:")
for x in class_kl[:8]:
    print(f"  {x['mode']} cond={x['cond']} {x['cls']} n={x['n']} 件={x['members']} KL*N={x['kl']*x['n']:.1f}")

# 全量学习后 vs 经验（看 Dirichlet 收缩能把拟合拉近多少）
counts_all = defaultdict(Counter)
for r in rounds:
    for o in r["obs"]:
        counts_all[(r["mode"], o["cond"], class_key(o["cid"], o["cond"]))][o["cid"]] += 1
pairs_l, kl_l = [], 0.0
for (mode, cond, cls), c in counts_all.items():
    total = sum(c.values())
    if cond not in (1, 3, 5, 6) or total < 3:
        continue
    for cid, n in c.items():
        f = n / total
        p = (prob[mode].get(cid, [0] * 7)[cond] * W + n) / (W + total)
        pairs_l.append((p, f))
        kl_l += f * math.log(f / max(p, 1e-9))
calib["learned_full"] = dict(n=len(pairs_l), spearman=spearman(pairs_l), kl=kl_l)
print("校准(全量学习后):", {k: round(v, 4) for k, v in calib["learned_full"].items()})

# 全库件数构成（不分场次）作为对照
baseline = Counter(meta[cid]["q"] for cid in meta)
btot = sum(baseline.values())
baseline_quality = {q: baseline[q] / btot for q in QUALITIES}
print("全库品质构成:", {k: round(v, 3) for k, v in baseline_quality.items()})

# ---------- 3. 留出 log-loss（分场次时间切分） ----------
def split_mode(frac=0.75):
    out = {}
    for m in MODES:
        rs = [r for r in rounds if r["mode"] == m]
        k = max(1, int(len(rs) * frac))
        out[m] = (rs[:k], rs[k:])
    return out

splits = split_mode()
train = [r for m in MODES for r in splits[m][0]]
test = [r for m in MODES for r in splits[m][1]]
for m in MODES:
    print(f"{m}: 训练 {len(splits[m][0])} 局 / 测试 {len(splits[m][1])} 局")

counts = defaultdict(Counter)
for r in train:
    for o in r["obs"]:
        counts[(r["mode"], o["cond"], class_key(o["cid"], o["cond"]))][o["cid"]] += 1


def learned_p(mode, cond, cls, cid, ctable):
    c = ctable.get((mode, cond, cls))
    total = sum(c.values()) if c else 0
    return (prob[mode][cid][cond] * W + (c.get(cid, 0) if c else 0)) / (W + total)


def evaluate(scenario):
    acc = defaultdict(list)
    for r in test:
        for o in r["obs"]:
            cond = o["cond"] if scenario == "A" else o["cond_wo"]
            cls = class_key(o["cid"], cond)
            if scenario == "A":
                p_uni = 1.0 / max(len(members_of(r["mode"], cond, cls)), 1)
                p_prior = prob[r["mode"]][o["cid"]][cond]
                p_learn = learned_p(r["mode"], cond, cls, o["cid"], counts)
            else:
                p_uni = 1.0 / max(len(members_of(r["mode"], cond, cls)), 1)
                p_prior = prob[r["mode"]][o["cid"]][cond]
                sub = defaultdict(Counter)
                for t in train:
                    for oo in t["obs"]:
                        if oo["cond_wo"] < 0:
                            continue
                        sub[(t["mode"], oo["cond_wo"], class_key(oo["cid"], oo["cond_wo"]))][oo["cid"]] += 1
                p_learn = learned_p(r["mode"], cond, cls, o["cid"], sub)
            acc[r["mode"]].append(( -math.log(max(p_uni, 1e-9)),
                                    -math.log(max(p_prior, 1e-9)),
                                    -math.log(max(p_learn, 1e-9))))
    out = {}
    for m in MODES:
        if not acc[m]:
            out[m] = dict(n=0)
            continue
        out[m] = dict(n=len(acc[m]),
                      uniform=st.mean(x[0] for x in acc[m]),
                      prior=st.mean(x[1] for x in acc[m]),
                      learned=st.mean(x[2] for x in acc[m]))
    return out

holdout_A = evaluate("A")
holdout_B = evaluate("B")
for m in MODES:
    print(f"[实况] {m}", {k: round(v, 4) if isinstance(v, float) else v for k, v in holdout_A[m].items()})
    print(f"[缺品质] {m}", {k: round(v, 4) if isinstance(v, float) else v for k, v in holdout_B[m].items()})

# 学习曲线（场景 A，测试集固定）
curve = {}
for k in range(5, len(train) + 1, max(1, len(train) // 14)):
    sub = defaultdict(Counter)
    for r in train[:k]:
        for o in r["obs"]:
            sub[(r["mode"], o["cond"], class_key(o["cid"], o["cond"]))][o["cid"]] += 1
    accs = defaultdict(list)
    for r in test:
        for o in r["obs"]:
            cls = class_key(o["cid"], o["cond"])
            p = learned_p(r["mode"], o["cond"], cls, o["cid"], sub)
            accs[r["mode"]].append(-math.log(max(p, 1e-9)))
    curve[k] = {m: (st.mean(accs[m]) if accs[m] else None) for m in MODES}

result = dict(quality_obs={m: dict(qdist_obs[m]) for m in MODES},
              quality_model=qdist_model,
              baseline_quality=baseline_quality,
              calibration=calib,
              class_kl=class_kl[:20],
              holdout_A=holdout_A, holdout_B=holdout_B,
              split={m: dict(train=len(splits[m][0]), test=len(splits[m][1])) for m in MODES},
              curve={str(k): v for k, v in curve.items()})
with open(os.path.join(ROOT, "data", "prob_analysis.json"), "w", encoding="utf-8") as f:
    json.dump(result, f, ensure_ascii=False, indent=2)
print("saved data/prob_analysis.json")
