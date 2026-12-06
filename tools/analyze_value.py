"""盲盒估值数据盘点：读 data\\history\\settle-*.json 的 auction 段 + boxValue。

输出：
  1. 每局明细（场次 / 总价值 / 程序估值 / 比值 / 各品质件数 / 格数）
  2. 各场次的分位数与比值统计
  3. 用「各品质件数 -> 整箱价值」做最小二乘，反解五个品质的隐含单价
"""
import glob
import json
import statistics
import sys

import numpy as np

QUAL = ["C", "B", "A", "S", "Z"]


def load():
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        box = d.get("boxValue") or 0
        a = d.get("auction") or {}
        if box <= 0:
            continue
        table = {t["key"]: t for t in a.get("table") or []}
        counts = {}
        for q in QUAL:
            t = table.get(q) or {}
            counts[q] = t.get("items") or 0
        rows.append(
            {
                "name": path.split("\\")[-1].split("/")[-1][7:-5],
                "mode": a.get("mode") or "?",
                "box": box,
                "expected": a.get("expected") or 0,
                "conservative": a.get("conservative") or 0,
                "cap": a.get("cap") or 0,
                "counts": counts,
                "items": a.get("items") or 0,
                "cells": sum((table.get(q) or {}).get("cells") or 0 for q in QUAL),
                "knownCells": a.get("knownCells") or 0,
                "refLow": a.get("refLow"),
                "refHigh": a.get("refHigh"),
            }
        )
    return rows


def q(vals, p):
    vals = sorted(vals)
    if not vals:
        return 0.0
    idx = round((len(vals) - 1) * p)
    return vals[max(0, min(len(vals) - 1, idx))]


def main():
    rows = load()
    print(f"{len(rows)} 局有真实 boxValue\n")
    print(f"{'局':<16}{'场次':<9}{'整箱':>10}{'程序估值':>11}{'比值':>7}{'格数':>5}  件数")
    for r in rows:
        ratio = r["box"] / r["expected"] if r["expected"] else 0
        cnt = " ".join(f"{q}{r['counts'][q]}" for q in QUAL if r["counts"][q])
        print(
            f"{r['name']:<16}{r['mode']:<9}{r['box']:>10,}{r['expected']:>11,.0f}"
            f"{ratio:>7.2f}{r['cells']:>5}  {cnt}"
        )

    print()
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        boxes = [r["box"] for r in sub]
        ratios = [r["box"] / r["expected"] for r in sub if r["expected"]]
        extra = (
            f"  |  真实/估值 中位={q(ratios,0.5):.2f} 范围 {min(ratios):.2f}~{max(ratios):.2f}"
            if ratios
            else ""
        )
        print(
            f"[{mode}] n={len(sub)}  整箱 min={min(boxes):,} p10={q(boxes,0.1):,} "
            f"p50={q(boxes,0.5):,} p90={q(boxes,0.9):,} max={max(boxes):,} "
            f"mean={statistics.mean(boxes):,.0f} mean-1σ={statistics.mean(boxes)-statistics.pstdev(boxes):,.0f} "
            f"mean+1σ={statistics.mean(boxes)+statistics.pstdev(boxes):,.0f}{extra}"
        )
        caps = [r["cap"] for r in sub if r["cap"]]
        if caps:
            over40 = sum(1 for c in caps if c > 400_000)
            print(
                f"       程序上限 cap：p50={q(caps,0.5):,.0f} max={max(caps):,.0f} "
                f">40万 的局数={over40}/{len(caps)}"
                f"  | 真实 box >40万 的局数={sum(1 for b in boxes if b > 400_000)}/{len(boxes)}"
            )

    # 正态性：偏度 / 峰度（手工算，不依赖 scipy）
    def moments(vals):
        n = len(vals)
        m = statistics.mean(vals)
        sd = statistics.pstdev(vals)
        if sd == 0:
            return 0.0, 0.0
        skew = sum(((v - m) / sd) ** 3 for v in vals) / n
        kurt = sum(((v - m) / sd) ** 4 for v in vals) / n - 3
        return skew, kurt

    print("\n形状检验（偏度=0 对称、峰度=0 正态）：")
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        if len(sub) < 5:
            continue
        sk, ku = moments([r["box"] for r in sub])
        sk_l, ku_l = moments([np.log(r["box"]) for r in sub])
        print(f"  [{mode}] 原始 偏度={sk:+.2f} 峰度={ku:+.2f}  |  log 偏度={sk_l:+.2f} 峰度={ku_l:+.2f}")

    # 最小二乘：boxValue ~ 各品质件数 * 单价
    a = np.array([[r["counts"][q] for q in QUAL] for r in rows], dtype=float)
    b = np.array([r["box"] for r in rows], dtype=float)
    coef, *_ = np.linalg.lstsq(a, b, rcond=None)
    print("\n隐含单价（最小二乘，含所有局）：")
    for q_, c in zip(QUAL, coef):
        print(f"  {q_} = {c:,.0f}")
    pred = a @ coef
    print(f"  拟合残差：中位 {statistics.median(abs(pred - b)):,.0f}  平均相对误差 {(abs(pred-b)/b).mean():.1%}")

    # 只用「有该品质的局」分场次解，看看样本够不够
    print("\n按场次分别反解：")
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        if len(sub) < 6:
            print(f"  [{mode}] n={len(sub)} 太少，跳过")
            continue
        aa = np.array([[r["counts"][q] for q in QUAL] for r in sub], dtype=float)
        bb = np.array([r["box"] for r in sub], dtype=float)
        cc, *_ = np.linalg.lstsq(aa, bb, rcond=None)
        parts = " ".join(f"{q_}={c:,.0f}" for q_, c in zip(QUAL, cc))
        print(f"  [{mode}] n={len(sub)}  {parts}")


if __name__ == "__main__":
    sys.exit(main())
