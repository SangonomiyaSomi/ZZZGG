"""局中每块的 expected（按品质+轮廓的池子期望）与结算后该块真实 DB 值的对照。

目的：看现有「单件预估」是按品质被系统性压扁了，还是随机噪声。
"""
import glob
import json
import os
import statistics

import pyodbc

DB = os.path.abspath(r"ZZZGG.accdb")


def pool():
    con = pyodbc.connect(f"Driver={{Microsoft Access Driver (*.mdb, *.accdb)}};DBQ={DB};")
    cur = con.cursor()
    cur.execute("SELECT AuctionId, ItemValue FROM tbCollection")
    out = {int(r[0]): float(r[1] or 0) for r in cur.fetchall()}
    con.close()
    return out


def main():
    p = pool()
    by_q = {}
    total_pairs = 0
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        a = d.get("auction") or {}
        auc = {(c.get("col"), c.get("row")): c for c in (a.get("cells") or [])}
        for it in d.get("items") or []:
            iid = it.get("itemId") or 0
            if iid not in p:
                continue
            key = (it.get("col"), it.get("row"))
            ac = auc.get(key)
            if not ac:
                continue
            q = it.get("quality") or ac.get("quality") or "?"
            exp = float(ac.get("expected") or 0)
            real = p[iid]
            if exp <= 0 or real <= 0:
                continue
            by_q.setdefault(q, []).append(real / exp)
            total_pairs += 1

    print(f"{total_pairs} 个「局中块 ↔ 结算真实件」配对\n")
    print(f"{'品质':<5}{'n':>5}{'真实/局中期望 中位':>20}{'min':>8}{'max':>8}")
    for q in "CBASZ":
        if q not in by_q:
            continue
        xs = by_q[q]
        print(f"{q:<5}{len(xs):>5}{statistics.median(xs):>20.2f}{min(xs):>8.2f}{max(xs):>8.2f}")
    allx = [x for xs in by_q.values() for x in xs]
    print(f"{'全部':<5}{len(allx):>5}{statistics.median(allx):>20.2f}{min(allx):>8.2f}{max(allx):>8.2f}")


if __name__ == "__main__":
    main()
