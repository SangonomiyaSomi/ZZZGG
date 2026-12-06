"""检验「自下而上」有多少信号：用数据库基准价算每局已知藏品的价值总和，
和真实 boxValue 做相关；再看品质构成加权价的相关。"""
import glob
import json
import os
import statistics

import numpy as np
import pyodbc

QUAL = ["C", "B", "A", "S", "Z"]
DB = os.path.abspath(r"ZZZGG.accdb")


def load_pool():
    cs = f"Driver={{Microsoft Access Driver (*.mdb, *.accdb)}};DBQ={DB};"
    con = pyodbc.connect(cs)
    cur = con.cursor()
    cur.execute(
        "SELECT AuctionId, ItemName, QualityCode, WidthCells, HeightCells, ItemValue FROM tbCollection"
    )
    pool = {}
    for row in cur.fetchall():
        pool[int(row[0])] = dict(name=row[1], q=row[2], w=row[3], h=row[4], v=float(row[5] or 0))
    con.close()
    return pool


def main():
    pool = load_pool()
    print(f"池子 {len(pool)} 件")

    # 每品质的基准价统计
    by_q = {}
    for it in pool.values():
        by_q.setdefault(it["q"], []).append(it["v"] / max(1, it["w"] * it["h"]))
    per_cell = {q: statistics.median(v) for q, v in by_q.items()}
    print("池子每格中位价：", {q: f"{per_cell[q]:,.0f}" for q in QUAL})

    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        box = d.get("boxValue") or 0
        a = d.get("auction") or {}
        if box <= 0 or (a.get("mode") or "?") == "?":
            continue
        items = d.get("items") or []
        known_val = 0.0
        known_cells = 0
        cnt = {q: 0 for q in QUAL}
        cnt_cells = {q: 0 for q in QUAL}
        miss = 0
        for it in items:
            iid = it.get("itemId") or 0
            if iid in pool:
                p = pool[iid]
                known_val += p["v"]
                known_cells += p["w"] * p["h"]
                cnt[p["q"]] += 1
                cnt_cells[p["q"]] += p["w"] * p["h"]
            else:
                miss += 1
        table = {t["key"]: t for t in a.get("table") or []}
        tcells = sum((table.get(q) or {}).get("cells") or 0 for q in QUAL)
        rows.append(dict(name=path.split("\\")[-1][7:-5], mode=a.get("mode"), box=box,
                         known_val=known_val, known_cells=known_cells, miss=miss,
                         cnt=cnt, cnt_cells=cnt_cells, tcells=tcells,
                         expected=a.get("expected") or 0))

    print(f"\n{len(rows)} 局")
    print(f"{'局':<16}{'场':<8}{'箱格':>4}{'认件':>4}{'认格':>4}{'基准值':>11}{'整箱':>11}{'基准/箱':>8}")
    for r in rows:
        r["est"] = sum(r["cnt_cells"][q] * per_cell[q] for q in QUAL)
        print(f"{r['name']:<16}{r['mode']:<8}{r['tcells']:>4}{sum(r['cnt'].values()):>4}"
              f"{r['known_cells']:>4}{r['known_val']:>11,.0f}{r['box']:>11,}{r['known_val']/r['box']:>8.2f}")

    print("\n相关性（vs 真实整箱价值）：")
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        if len(sub) < 5:
            continue
        bx = np.array([r["box"] for r in sub], float)
        kv = np.array([r["known_val"] for r in sub], float)
        est = np.array([r["known_val"] + max(0, r["tcells"] - r["known_cells"]) * per_cell["S"] * 0.15 for r in sub])
        ex = np.array([r["expected"] for r in sub], float)
        print(f"  [{mode}] n={len(sub)}  识别基准值~箱: {np.corrcoef(kv,bx)[0,1]:+.3f}"
              f"   log: {np.corrcoef(np.log1p(kv),np.log(bx))[0,1]:+.3f}"
              f"   现网 expected: {np.corrcoef(ex,bx)[0,1]:+.3f}")
        # 基准值/箱 的中位倍数（就是单件真实价格的放大系数）
        mult = [r["box"] / r["known_val"] for r in sub if r["known_val"] > 0]
        print(f"       箱/基准 倍数：min {min(mult):.1f} p50 {statistics.median(mult):.1f} max {max(mult):.1f}")


if __name__ == "__main__":
    main()
