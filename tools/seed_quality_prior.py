"""按场次的品质分布给 Probability1/2/3 灌初始先验。

思路
----
条件只告诉「格子里已知哪些字段」。当条件里**不含品质**时，某件藏品出现的
相对概率还取决于「这个场次会抽出哪些品质」：

    P(藏品 | 条件, 场次) ∝ P(条件 | 藏品) × P(品质 | 场次)

所以：
  - 含品质的列（KnownQuality / KnownOutlineQuality / KnownQualityType / KnownAll）
    类内已是同品质，保持均分；
  - 不含品质的列（KnownOutline / KnownType / KnownOutlineType）
    类内按 P(品质 | 场次) 分配，同品质内再均分；
  - 每列按类归一到 1。

P(品质 | 场次) 从 `data/history/settle-*.json` 的已识别格子统计（件数法）。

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


def quality_distribution(history_dir):
    dist = defaultdict(Counter)
    for f in sorted(glob.glob(os.path.join(history_dir, "settle-*.json"))):
        d = json.load(open(f, encoding="utf-8"))
        mode = d.get("mode")
        if not mode:
            continue
        for it in d.get("items", []):
            q = it.get("correctedQuality") or it.get("quality")
            if q:
                dist[mode][q] += 1
    result = {}
    for mode, tbl in MODES:
        c = dist[mode]
        total = sum(c.values())
        result[mode] = {q: (c[q] / total if total else 0.0) for q in "CBAZS"}
    return result


def class_key(w, h, q, t):
    key = f"{w}x{h}"
    return (key, q, t, f"{key}|{q}", f"{key}|{t}", f"{q}|{t}", f"{key}|{q}|{t}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default="ZZZGG.accdb")
    ap.add_argument("--history", default="data/history")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    db = os.path.abspath(args.db)

    qdist = quality_distribution(args.history)
    print("P(品质|场次)：")
    for mode, _ in MODES:
        print("  ", mode, {k: round(v, 4) for k, v in qdist[mode].items()})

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
                q = items[cid][2]
                group = members[ci][keys[cid][ci]]
                denom = sum(qdist[mode].get(items[g][2], 0.0) for g in group)
                vals.append(qdist[mode].get(q, 0.0) / denom if denom > 0 else 1.0 / len(group))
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
        for cid, vals in new.items():
            cur.execute(f"update {table} set " + ",".join(f"{c}=?" for c in COLS) + " where CollectionID=?",
                        *vals, cid)
        cn.commit()
        print(f"{table}: 写入 {len(new)} 行")

    if not args.dry_run:
        # 抽样：2x1 战术装备
        cur.execute("select CollectionID, ItemName, QualityCode from tbCollection "
                    "where WidthCells=2 and HeightCells=1 and CategoryName='战术装备'")
        sample = cur.fetchall()
        if sample:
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
