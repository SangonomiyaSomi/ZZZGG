"""给 Probability1/2/3 灌「按场次 + 按类内品质构成」的初始先验，并同步 ProbabilityInitial1/2/3。

思路
----
条件只告诉「格子里已知哪些字段」。当条件里**不含品质**时，某件藏品出现的
相对概率取决于「这个场次、这个尺寸/类型类里会抽出哪些品质」：

    P(藏品 | 条件, 场次) ∝ P(条件 | 藏品) × P(品质 | 场次, 类)

所以：
  - 含品质的列（KnownQuality / KnownOutlineQuality / KnownQualityType / KnownAll）
    类内已是同品质，保持均分；
  - 不含品质的列（KnownOutline / KnownType / KnownOutlineType）
    类内按 P(品质 | 场次, 该类) 分配，同品质内再均分；
  - 每列按类归一到 1。

P(品质 | 场次, 类) 从 `data/history/settle-*.json` 统计（件数法），
样本不足时用 P(品质 | 场次) 做 Laplace 平滑回退。

ProbabilityInitial1/2/3 保存的就是这份初始值，设置页「将概率重置为初始值」
从它复制回 Probability1/2/3。

用法
----
    python tools/seed_quality_prior.py [--dry-run] [--db ZZZGG.accdb]
"""
import argparse
import glob
import json
import os
import shutil
import sys
from collections import Counter, defaultdict
from datetime import datetime

import pyodbc

COLS = ["KnownOutline", "KnownQuality", "KnownType", "KnownOutlineQuality",
        "KnownOutlineType", "KnownQualityType", "KnownAll"]
HAS_QUALITY = [False, True, False, True, False, True, True]
MODES = [("common", "Probability1"), ("newrich", "Probability2"), ("rich", "Probability3")]
SMOOTH = 10.0
QUALITIES = "CBAZS"


def load_history(history_dir):
    """返回 (mode, cond, 类键) → 品质计数，以及 (mode) → 品质计数。"""
    per_class = defaultdict(Counter)
    per_mode = defaultdict(Counter)
    for f in sorted(glob.glob(os.path.join(history_dir, "settle-*.json"))):
        try:
            d = json.load(open(f, encoding="utf-8"))
        except Exception:
            continue
        mode = d.get("mode")
        if mode not in ("common", "newrich", "rich"):
            continue
        for it in d.get("items", []):
            q = it.get("correctedQuality") or it.get("quality")
            if not q:
                continue
            per_mode[mode][q] += 1
            w = it.get("spanCols") or 1
            h = it.get("spanRows") or 1
            size = f"{w}x{h}"
            t = it.get("type")
            # 只统计「不含品质」的三列对应的类
            per_class[(mode, 0, size)][q] += 1
            if t:
                per_class[(mode, 2, t)][q] += 1
                per_class[(mode, 4, f"{size}|{t}")][q] += 1
    return per_class, per_mode


def class_key(w, h, q, t):
    key = f"{w}x{h}"
    return (key, q, t, f"{key}|{q}", f"{key}|{t}", f"{q}|{t}", f"{key}|{q}|{t}")


def build_quality_tables(per_class, per_mode):
    """把类内品质计数平滑成分布。"""
    out = {}
    for mode in ("common", "newrich", "rich"):
        base = per_mode[mode]
        total = sum(base.values()) or 1
        glob = {q: base[q] / total for q in QUALITIES}
        for (m, cond, k), c in per_class.items():
            if m != mode:
                continue
            n = sum(c.values())
            out[(mode, cond, k)] = {
                q: (c.get(q, 0) + SMOOTH * glob[q]) / (n + SMOOTH) for q in QUALITIES
            }
        out[(mode, "global")] = glob
    return out


def dist_for(quality_tables, mode, cond, key):
    return quality_tables.get((mode, cond, key)) or quality_tables[(mode, "global")]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default="ZZZGG.accdb")
    ap.add_argument("--history", default="data/history")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    db = os.path.abspath(args.db)

    per_class, per_mode = load_history(args.history)
    quality_tables = build_quality_tables(per_class, per_mode)
    print("P(品质|场次) 全局：")
    for mode in ("common", "newrich", "rich"):
        print("  ", mode, {k: round(v, 4) for k, v in quality_tables[(mode, "global")].items()})

    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    backup = os.path.join(os.path.dirname(db), f"ZZZGG_backup_{stamp}.accdb")
    if not args.dry_run:
        shutil.copy2(db, backup)
        print("备份 ->", backup)

    cn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + db)
    cur = cn.cursor()
    cur.execute("select CollectionID, WidthCells, HeightCells, QualityCode, CategoryName from tbCollection")
    items = {}
    for r in cur.fetchall():
        items[r[0]] = (r[1], r[2], r[3], r[4])

    for mode, table in MODES:
        cur.execute("select CollectionID, " + ",".join(COLS) + " from " + table)
        rows = cur.fetchall()
        if not rows:
            print(f"{table}: 空表，跳过")
            continue
        keys = {r[0]: class_key(*items[r[0]]) if r[0] in items else None for r in rows}
        members = [defaultdict(list) for _ in COLS]
        for r in rows:
            if keys[r[0]] is None:
                continue
            for ci in range(7):
                members[ci][keys[r[0]][ci]].append(r[0])

        new = {}
        for r in rows:
            cid = r[0]
            if keys[r[0]] is None:
                continue
            vals = []
            for ci in range(7):
                if HAS_QUALITY[ci]:
                    vals.append(1.0 / len(members[ci][keys[cid][ci]]))
                    continue
                group = members[ci][keys[cid][ci]]
                q = items[cid][2]
                dist = dist_for(quality_tables, mode, ci, keys[cid][ci])
                denom = sum(dist.get(items[g][2], 0.0) for g in group)
                vals.append(dist.get(q, 0.0) / denom if denom > 0 else 1.0 / len(group))
            new[cid] = vals

        bad = 0
        for ci in range(7):
            for k, group in members[ci].items():
                s = sum(new[g][ci] for g in group)
                if abs(s - 1.0) > 1e-6:
                    bad += 1
        print(f"{table} ({mode}): rows={len(new)} 类内和异常={bad}")
        if args.dry_run:
            continue

        # 初始值快照表：先删后建（结构复制主表），再把初始值写进两张表
        init = "ProbabilityInitial" + table[-1]
        try:
            cur.execute(f"DROP TABLE {init}")
        except Exception:
            pass
        cur.execute(f"SELECT * INTO {init} FROM {table}")
        for cid, vals in new.items():
            sql = (f"update {table} set " + ",".join(f"{c}=?" for c in COLS) + " where CollectionID=?")
            cur.execute(sql, *vals, cid)
            sql2 = (f"update {init} set " + ",".join(f"{c}=?" for c in COLS) + " where CollectionID=?")
            cur.execute(sql2, *vals, cid)
        cn.commit()
        cur.execute(f"select count(*) from {init}")
        print(f"{table}: 写入 {len(new)} 行；{init} 行数={cur.fetchone()[0]}")

    if not args.dry_run:
        cur.execute("select CollectionID, ItemName, QualityCode from tbCollection "
                    "where WidthCells=2 and HeightCells=1 and CategoryName='战术装备'")
        sample = cur.fetchall()
        cur.execute("select CollectionID, KnownOutline from Probability1")
        p1 = {r[0]: r[1] for r in cur.fetchall()}
        cur.execute("select CollectionID, KnownOutline from Probability3")
        p3 = {r[0]: r[1] for r in cur.fetchall()}
        print("\n抽样 2x1 战术装备（KnownOutline 列）：")
        for cid, name, q in sample[:8]:
            print(f"  {name}({q})  common={p1.get(cid, 0):.5f}  rich={p3.get(cid, 0):.5f}")
    cn.close()


if __name__ == "__main__":
    sys.exit(main())
