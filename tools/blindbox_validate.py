"""用历史结算模拟新估值公式，跟现网对比。

新公式（本轮改造后）：
    已经认出具体藏品的格子   → 数据库基准价 × 场次倍数 K
    认不出/未揭示的格子       → 原来的候选池期望（保持不变）
    整箱上限 cap = final × e^(+1.2816σ)，下限 = final × e^(-1.2816σ)

历史 json 里 auction.cells 保存的是局中每格的旧期望，用来代表「认不出的格子」。
"""
import glob
import json
import math
import os
import statistics

import pyodbc

DB = os.path.abspath(r"ZZZGG.accdb")
MODEL = {
    "common": (1.13, 0.23),
    "newrich": (1.44, 0.52),
    "rich": (1.61, 0.25),
}
Z = 1.2816


def pool():
    con = pyodbc.connect(f"Driver={{Microsoft Access Driver (*.mdb, *.accdb)}};DBQ={DB};")
    cur = con.cursor()
    cur.execute("SELECT AuctionId, ItemValue FROM tbCollection")
    out = {int(r[0]): float(r[1] or 0) for r in cur.fetchall()}
    con.close()
    return out


def main() -> None:
    p = pool()
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        a = d.get("auction") or {}
        box = d.get("boxValue") or 0
        mode = a.get("mode")
        if box <= 0 or mode not in MODEL:
            continue
        k, sigma = MODEL[mode]
        by_pos = {(c.get("col"), c.get("row")): c for c in (a.get("cells") or [])}

        known = 0.0
        unknown = 0.0
        for it in d.get("items") or []:
            iid = it.get("itemId") or 0
            ac = by_pos.get((it.get("col"), it.get("row")))
            if iid in p and p[iid] > 0:
                known += p[iid] * k
            elif ac and (ac.get("expected") or 0) > 0:
                unknown += float(ac["expected"])

        old_final = float(a.get("expected") or 0)
        new_final = known + unknown
        cap = new_final * math.exp(Z * sigma)
        rows.append(dict(name=path.split("\\")[-1][7:-5], mode=mode, box=box, known=known,
                         unknown=unknown, old=old_final, new=new_final, cap=cap,
                         has_auction=bool(a.get("cells"))))

    print(f"{len(rows)} 局\n")
    print(f"{'局':<18}{'场':<9}{'真实箱':>10}{'已知件×k':>11}{'未知格':>10}{'新估':>10}{'误差':>7}{'旧估':>10}{'旧误差':>7}")
    for r in rows:
        e_new = abs(r["new"] - r["box"]) / r["box"]
        e_old = abs(r["old"] - r["box"]) / r["box"] if r["old"] else float("nan")
        print(f"{r['name']:<18}{r['mode']:<9}{r['box']:>10,}{r['known']:>11,.0f}{r['unknown']:>10,.0f}"
              f"{r['new']:>10,.0f}{e_new:>7.0%}{r['old']:>10,.0f}{e_old:>7.0%}")

    def report(label, mode, pick):
        sub = [r for r in rows if r["mode"] == mode and pick(r) > 0]
        if not sub:
            return
        errs = [abs(pick(r) - r["box"]) / r["box"] for r in sub]
        print(f"  [{label} {mode}] n={len(sub)} 中位误差 {statistics.median(errs):.1%}")

    print("\n分场次中位误差：")
    for mode in MODEL:
        report("新", mode, lambda r: r["new"])
        report("仅已知件", mode, lambda r: r["known"])
        report("旧", mode, lambda r: r["old"])

    print("\ncap（新上限）覆盖率：")
    for mode in MODEL:
        sub = [r for r in rows if r["mode"] == mode]
        cov = sum(1 for r in sub if r["box"] <= r["cap"]) / len(sub)
        print(f"  {mode}: {cov:.1%}  (n={len(sub)})")
    all_cov = sum(1 for r in rows if r["box"] <= r["cap"]) / len(rows)
    print(f"  全部: {all_cov:.1%}")


if __name__ == "__main__":
    main()
