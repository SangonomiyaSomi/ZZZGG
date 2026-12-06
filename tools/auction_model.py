"""验证「局中模型」：只用 auction 快照里已经识别出具体藏品的那部分，能否预测整箱价值。

auction.items 是局中拍下的快照（此时只有部分格子可见），itemId 非空 = 已经识别出是哪一件。
"""
import glob
import json
import math
import os
import statistics

import pyodbc

DB = os.path.abspath(r"ZZZGG.accdb")
K = {"common": 1.13, "newrich": 1.44, "rich": 1.61}


def pool():
    con = pyodbc.connect(f"Driver={{Microsoft Access Driver (*.mdb, *.accdb)}};DBQ={DB};")
    cur = con.cursor()
    cur.execute("SELECT AuctionId, ItemValue, WidthCells, HeightCells FROM tbCollection")
    out = {}
    for r in cur.fetchall():
        out[int(r[0])] = (float(r[1] or 0), int(r[2] or 1) * int(r[3] or 1))
    con.close()
    return out


def corr(xs, ys):
    if len(xs) < 3:
        return float("nan")
    mx, my = statistics.mean(xs), statistics.mean(ys)
    sx = math.sqrt(sum((x - mx) ** 2 for x in xs))
    sy = math.sqrt(sum((y - my) ** 2 for y in ys))
    return sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / (sx * sy) if sx and sy else float("nan")


def main():
    p = pool()
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        a = d.get("auction") or {}
        box = d.get("boxValue") or 0
        mode = a.get("mode")
        if box <= 0 or mode not in K:
            continue
        known_v, known_cells, items = 0.0, 0, a.get("items") or []
        total = 0
        for it in items:
            total += int(it.get("spanCols") or 1) * int(it.get("spanRows") or 1)
            iid = it.get("itemId") or 0
            if iid in p:
                known_v += p[iid][0]
                known_cells += p[iid][1]
        rows.append(dict(name=path.split("\\")[-1][7:-5], mode=mode, box=box, kv=known_v,
                         kc=known_cells, total=total, n=len(items),
                         expected=a.get("expected") or 0))

    print(f"{len(rows)} 局有 auction 快照\n")
    print(f"{'局':<18}{'场':<9}{'箱':>10}{'件':>5}{'总格':>6}{'认出值':>10}{'认出格':>7}{'×k':>10}{'误差':>8}")
    for r in rows:
        est = r["kv"] * K[r["mode"]]
        err = abs(est - r["box"]) / r["box"]
        print(f"{r['name']:<18}{r['mode']:<9}{r['box']:>10,}{r['n']:>5}{r['total']:>6}"
              f"{r['kv']:>10,.0f}{r['kc']:>7}{est:>10,.0f}{err:>8.0%}")

    for mode in K:
        sub = [r for r in rows if r["mode"] == mode and r["kv"] > 0]
        if not sub:
            continue
        xs = [r["box"] for r in sub]
        ys = [r["kv"] * K[mode] for r in sub]
        errs = [abs(y - x) / x for x, y in zip(xs, ys)]
        cov = sum(1 for x, y in zip(xs, ys) if float(x) * 0.75 <= float(y) * 1.0 * 1.0
                  or x >= y * 1.0)  # 仅占位
        print(f"\n[{mode}] n={len(sub)} 认出值×k 与箱 pearson={corr(xs, ys):.3f} "
              f"中位误差={statistics.median(errs):.1%}")
        # 用已认出的格数比例外推：假设未认出部分是同样的价值密度
        ext = [r["kv"] * K[mode] * (r["total"] / r["kc"]) if r["kc"] else 0 for r in sub]
        errs2 = [abs(e - r["box"]) / r["box"] for e, r in zip(ext, sub)]
        print(f"    格数比例外推：中位误差={statistics.median(errs2):.1%}  "
              f"认出格占比中位={statistics.median([r['kc'] / r['total'] for r in sub]):.0%}")


if __name__ == "__main__":
    main()
