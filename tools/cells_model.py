"""只看「格数 -> 整箱价值」这条主线：拟合每个场次的对数线性曲线与分位残差，
用留一法评估 P50/P90 曲线，对比现网的 expected / cap。
"""
import glob
import json
import math
import statistics

import numpy as np

QUAL = ["C", "B", "A", "S", "Z"]


def load():
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        box = d.get("boxValue") or 0
        a = d.get("auction") or {}
        if box <= 0 or (a.get("mode") or "?") == "?":
            continue
        table = {t["key"]: t for t in a.get("table") or []}
        counts = {q: (table.get(q) or {}).get("items") or 0 for q in QUAL}
        cells = sum((table.get(q) or {}).get("cells") or 0 for q in QUAL)
        if cells <= 0:
            cells = sum(c["spanCols"] * c["spanRows"] for c in (a.get("cells") or []))
        rows.append(dict(name=path.split("\\")[-1][7:-5], mode=a.get("mode"), box=box,
                         cells=cells, counts=counts, expected=a.get("expected") or 0,
                         cap=a.get("cap") or 0, n=sum(counts.values())))
    return rows


def fit(rows):
    """每个场次：log(box) = a + b*log(cells)，返回 a,b 与残差分位。"""
    out = {}
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        xs = np.log([r["cells"] for r in sub])
        ys = np.log([r["box"] for r in sub])
        A = np.vstack([np.ones_like(xs), xs]).T
        coef, *_ = np.linalg.lstsq(A, ys, rcond=None)
        resid = ys - A @ coef
        out[mode] = dict(a=coef[0], b=coef[1], resid=resid, n=len(sub))
    return out


def pred(fitres, mode, cells, q=0.5):
    f = fitres.get(mode)
    if not f:
        return 0.0
    z = 0.0 if q == 0.5 else float(np.quantile(f["resid"], q))
    return math.exp(f["a"] + f["b"] * math.log(cells) + z)


def main():
    rows = load()
    print(f"{len(rows)} 局\n")
    print(f"{'局':<16}{'场':<8}{'格':>4}{'件':>4}{'整箱':>11}{'现估':>11}{'现估/真':>8}{'现cap':>11}{'cap/真':>8}")
    for r in rows:
        print(f"{r['name']:<16}{r['mode']:<8}{r['cells']:>4}{r['n']:>4}{r['box']:>11,}"
              f"{r['expected']:>11,.0f}{r['expected']/r['box']:>8.2f}{r['cap']:>11,.0f}{r['cap']/r['box']:>8.2f}")

    f = fit(rows)
    for mode, v in f.items():
        print(f"\n[{mode}] n={v['n']}  log(box) = {v['a']:.3f} + {v['b']:.3f}*log(cells)"
              f"  残差 σ={v['resid'].std():.3f}")

    # 留一法：用其余局拟合该场曲线，预测留出局
    print("\n留一法误差（相对）：")
    for q, label in [(0.5, "P50"), (0.9, "P90")]:
        errs, cover = [], 0
        for i, r in enumerate(rows):
            train = rows[:i] + rows[i + 1:]
            ff = fit(train)
            p = pred(ff, r["mode"], r["cells"], q)
            if p > 0:
                errs.append(abs(p - r["box"]) / r["box"])
                if r["box"] <= p:
                    cover += 1
        print(f"  {label}: 中位误差 {statistics.median(errs):.1%}  平均 {statistics.mean(errs):.1%}"
              f"  覆盖率(真实<=预测) {cover/len(errs):.1%}")

    # 现网 cap 的覆盖率
    cap_cover = sum(1 for r in rows if r["box"] <= r["cap"]) / len(rows)
    exp_cover = sum(1 for r in rows if r["box"] <= r["expected"]) / len(rows)
    print(f"\n现网：expected 覆盖率 {exp_cover:.1%}，cap 覆盖率 {cap_cover:.1%}（理想 P50≈50%、P90≈90%）")

    # 只看 common：现网 cap > 40万 的比例 vs 真实
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r for r in rows if r["mode"] == mode]
        print(f"\n[{mode}] n={len(sub)}")
        print(f"  真实 box：min={min(r['box'] for r in sub):,} p50={np.quantile([r['box'] for r in sub],.5):,.0f} max={max(r['box'] for r in sub):,}")
        print(f"  现网 expected p50={np.quantile([r['expected'] for r in sub],.5):,.0f}  cap p90={np.quantile([r['cap'] for r in sub],.9):,.0f}")


if __name__ == "__main__":
    main()
