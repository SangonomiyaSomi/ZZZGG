"""验证「场次对数正态」方案：整箱价值 = 识别基准价 × 场次倍数，三档用分位数。

输出：
  1. 每场次的 k（箱/基准）中位、log 残差 sigma
  2. 留一法：用其余局估 k 与 sigma，预测留出局的 P10/P50/P90，看中位误差与覆盖率
  3. 对比现网 expected / cap
"""
import glob
import json
import math
import os
import statistics

import numpy as np
import pyodbc

QUAL = ["C", "B", "A", "S", "Z"]
DB = os.path.abspath(r"ZZZGG.accdb")


def load_pool():
    con = pyodbc.connect(f"Driver={{Microsoft Access Driver (*.mdb, *.accdb)}};DBQ={DB};")
    cur = con.cursor()
    cur.execute("SELECT AuctionId, QualityCode, WidthCells, HeightCells, ItemValue FROM tbCollection")
    pool = {}
    for row in cur.fetchall():
        pool[int(row[0])] = dict(q=row[1], w=int(row[2] or 1), h=int(row[3] or 1), v=float(row[4] or 0))
    con.close()
    return pool


def load(pool):
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        box = d.get("boxValue") or 0
        a = d.get("auction") or {}
        if box <= 0 or (a.get("mode") or "?") == "?":
            continue
        base = 0.0
        cells = 0
        for it in d.get("items") or []:
            iid = it.get("itemId") or 0
            if iid in pool:
                p = pool[iid]
                base += p["v"]
                cells += p["w"] * p["h"]
        rows.append(dict(name=path.split("\\")[-1][7:-5], mode=a.get("mode"), box=box,
                         base=base, cells=cells, expected=a.get("expected") or 0, cap=a.get("cap") or 0))
    return rows


def fit_k(sub):
    ks = [r["box"] / r["base"] for r in sub if r["base"] > 0]
    return statistics.median(ks)


def fit_sigma(sub, k):
    resid = [math.log(r["box"] / (r["base"] * k)) for r in sub if r["base"] > 0]
    return float(np.std(resid, ddof=1)) if len(resid) > 2 else 0.5


def main():
    pool = load_pool()
    rows = load(pool)
    print(f"{len(rows)} 局\n")

    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        k = fit_k(sub)
        s = fit_sigma(sub, k)
        q10 = math.exp(-1.2816 * s)
        q90 = math.exp(1.2816 * s)
        print(f"[{mode}] n={len(sub)}  k=箱/基准 中位 {k:.2f}  log σ={s:.2f}"
              f"  => P10={k*q10:.2f}×基准  P90={k*q90:.2f}×基准")

    print("\n留一法（P50 用中位 k，P90 用 log-normal 上分位）：")
    for q, label in [(0.5, "P50"), (0.9, "P90")]:
        errs, cover = [], 0
        for i, r in enumerate(rows):
            train = rows[:i] + rows[i + 1:]
            sub = [x for x in train if x["mode"] == r["mode"]]
            if len(sub) < 3 or r["base"] <= 0:
                continue
            k = fit_k(sub)
            s = fit_sigma(sub, k)
            z = {0.5: 0.0, 0.9: 1.2816}[q]
            p = r["base"] * k * math.exp(z * s)
            errs.append(abs(p - r["box"]) / r["box"])
            if r["box"] <= p:
                cover += 1
        print(f"  {label}: 中位误差 {statistics.median(errs):.1%}  平均 {statistics.mean(errs):.1%}"
              f"  覆盖率 {cover/len(errs):.1%}")

    # 现网对照
    errs_ex = [abs(r["expected"] - r["box"]) / r["box"] for r in rows if r["expected"] > 0]
    cover_cap = sum(1 for r in rows if r["box"] <= r["cap"]) / len(rows)
    print(f"\n现网 expected：中位误差 {statistics.median(errs_ex):.1%}  平均 {statistics.mean(errs_ex):.1%}"
          f"   cap 覆盖率 {cover_cap:.1%}")

    # 直接用全量 k 的误差（相当于样本充足时的上限）
    errs = []
    for r in rows:
        sub = [x for x in rows if x["mode"] == r["mode"]]
        k = fit_k(sub)
        if r["base"] > 0:
            errs.append(abs(r["base"] * k - r["box"]) / r["box"])
    print(f"全量 k（无留一）：中位误差 {statistics.median(errs):.1%}")


if __name__ == "__main__":
    main()
