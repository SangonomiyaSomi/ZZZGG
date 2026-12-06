"""比较几种「整箱价值」模型在实战数据上的预测误差（留一交叉验证）。

模型：
  A. box = cells * k(mode)                      —— 只按场次每格单价
  B. box = Σ n_q * p_q(mode)                    —— 场次 × 品质单价（岭回归，先验=池子每格价×格数占比）
  C. log(box) = a(mode) + b * log(cells)        —— 对数线性
  D. 现网算法：auction.expected                  —— 直接拿归档里的程序估值当预测
"""
import glob
import json
import statistics

import numpy as np

QUAL = ["C", "B", "A", "S", "Z"]
# 池子每格中位价（来自 ZZZGG.accdb 的 tbCollection，前面已查）
POOL_PER_CELL = {"C": 178, "B": 784, "A": 15287, "S": 54586, "Z": 305500}


def load():
    rows = []
    for path in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(path, encoding="utf-8"))
        box = d.get("boxValue") or 0
        a = d.get("auction") or {}
        if box <= 0:
            continue
        mode = a.get("mode") or "?"
        if mode == "?":
            continue
        table = {t["key"]: t for t in a.get("table") or []}
        counts = {q: (table.get(q) or {}).get("items") or 0 for q in QUAL}
        cells = sum((table.get(q) or {}).get("cells") or 0 for q in QUAL)
        if cells <= 0:
            cells = sum(
                c["spanCols"] * c["spanRows"] for c in (a.get("cells") or [])
            )
        rows.append(
            dict(mode=mode, box=box, counts=counts, cells=cells,
                 expected=a.get("expected") or 0, cap=a.get("cap") or 0)
        )
    return rows


def solve(rows, ridge=0.0, prior=None):
    """ridge=λ；prior 是 5 维先验单价。"""
    a = np.array([[r["counts"][q] for q in QUAL] for r in rows], dtype=float)
    b = np.array([r["box"] for r in rows], dtype=float)
    if ridge > 0 and prior is not None:
        reg = np.sqrt(ridge) * np.eye(5)
        aa = np.vstack([a, reg])
        bb = np.concatenate([b, np.sqrt(ridge) * np.asarray(prior, float)])
        coef, *_ = np.linalg.lstsq(aa, bb, rcond=None)
    else:
        coef, *_ = np.linalg.lstsq(a, b, rcond=None)
    return coef


def predict_b(coef, row):
    return sum(row["counts"][q] * coef[i] for i, q in enumerate(QUAL))


def fit_per_cell(rows):
    """按场次拟合 k = box / cells 的中位数。"""
    out = {}
    for mode in sorted({r["mode"] for r in rows}):
        sub = [r["box"] / r["cells"] for r in rows if r["mode"] == mode]
        out[mode] = statistics.median(sub)
    return out


def fit_log(rows):
    out = {}
    for mode in sorted({r["mode"] for r in rows}):
        xs = np.log([r["cells"] for r in rows if r["mode"] == mode])
        ys = np.log([r["box"] for r in rows if r["mode"] == mode])
        if len(xs) < 3:
            out[mode] = (float(np.mean(ys)), 0.0)
            continue
        A = np.vstack([np.ones_like(xs), xs]).T
        coef, *_ = np.linalg.lstsq(A, ys, rcond=None)
        out[mode] = (coef[0], coef[1])
    return out


def loo(rows, mode_fn, ridge=0.0, prior_fn=None):
    """留一法：每次留一局，用其余局拟合，再预测这一局。返回相对误差列表。"""
    errs = []
    for i, row in enumerate(rows):
        train = rows[:i] + rows[i + 1:]
        pred = mode_fn(train, row)
        errs.append(abs(pred - row["box"]) / row["box"])
    return errs


def main():
    rows = load()
    print(f"{len(rows)} 局（已排除未知场次）\n")

    per_cell = fit_per_cell(rows)
    print("每格中位单价 k(mode)：", {m: f"{v:,.0f}" for m, v in per_cell.items()})

    def pred_a(train, row):
        k = fit_per_cell(train).get(row["mode"])
        if k is None:
            k = statistics.median([t["box"] / t["cells"] for t in train])
        return k * row["cells"]

    def pool_prior(train):
        # 先验：池子每格价 × 该场平均每件格数，粗略即可
        per_item = statistics.mean([t["cells"] / max(1, sum(t["counts"].values())) for t in train])
        return [POOL_PER_CELL[q] * per_item for q in QUAL]

    def make_b(ridge):
        def f(train, row):
            coef = solve(train, ridge=ridge, prior=pool_prior(train))
            return max(0.0, predict_b(coef, row))
        return f

    log_fit = fit_log(rows)

    def pred_c(train, row):
        m = fit_log(train).get(row["mode"])
        if m is None:
            return statistics.median([t["box"] for t in train])
        a, b = m
        return float(np.exp(a + b * np.log(row["cells"])))

    def pred_d(_train, row):
        return row["expected"] if row["expected"] > 0 else 0

    variants = [
        ("A 每格单价", pred_a),
        ("B 品质单价(无岭)", make_b(0)),
        ("B 品质单价(λ=1e8)", make_b(1e8)),
        ("B 品质单价(λ=1e10)", make_b(1e10)),
        ("C 对数线性", pred_c),
        ("D 现网 expected", pred_d),
    ]
    for name, fn in variants:
        errs = loo(rows, fn)
        errs = [e for e in errs if e < 100]
        print(
            f"\n{name}: 中位相对误差 {statistics.median(errs):.1%}  "
            f"平均 {statistics.mean(errs):.1%}  P90 {sorted(errs)[int(len(errs)*0.9)]:.1%}"
        )
        print(f"   各局预测 vs 实际：")
        for row in rows:
            pred = fn(rows, row)  # 全量拟合看拟合优度（非 LOO）
        # 上面只打印一次全量拟合的系数
    # 打印全量拟合的 B 系数
    coef = solve(rows, ridge=1e10, prior=pool_prior(rows))
    print("\n全量 B 模型（λ=1e10）单价：", " ".join(f"{q}={c:,.0f}" for q, c in zip(QUAL, coef)))
    print("池子先验：", pool_prior(rows))


if __name__ == "__main__":
    main()
