# -*- coding: utf-8 -*-
"""按出价公式估算各场「能盈利的概率」。

数据：data/history/settle-*.json 的 boxValue（整箱实际价值）与 winnerCost（当局成交价）。
模型：
  P(中标|Y)   = P(winnerCost <= Y)            —— 历史成交价的经验分布
  P(盈利|Y)   = P(box > Y + 入场费)           —— 整箱价值按对数正态拟合
  P(中标且盈利) = P(中标) * P(盈利)            —— 近似独立
  期望净收益   = -F + P(中标) * (E[box] - Y)   —— 入场费每局都付；E[box] 用经验均值
"""
import glob
import json
import math
import statistics as st

MODES = {
    "common":  dict(label="大众场", fee=0.0,  a=2.0,  b=2.0,  cap=40.0,  drop=80.0),
    "newrich": dict(label="新贵场", fee=5.0,  a=25.0, b=25.0, cap=700.0, drop=900.0),
    "rich":    dict(label="富豪场", fee=10.0, a=60.0, b=50.0, cap=1200.0, drop=1500.0),
}


def load():
    by = {m: {"box": [], "win": []} for m in MODES}
    dropped = []
    for f in sorted(glob.glob("data/history/settle-*.json")):
        d = json.load(open(f, encoding="utf-8"))
        a = d.get("auction") or {}
        m = a.get("mode") or d.get("mode")
        box = d.get("boxValue")
        win = d.get("winnerCost")
        if m not in MODES or not box:
            continue
        box /= 1e4
        if box > MODES[m]["drop"]:
            dropped.append((m, box, f[-18:-5]))
            continue
        by[m]["box"].append(box)
        if win:
            by[m]["win"].append(win / 1e4)
    return by, dropped


def p_box_gt(cost, med, sig):
    if cost <= 0:
        return 1.0
    z = (math.log(cost) - math.log(med)) / (sig * math.sqrt(2.0))
    return 0.5 * math.erfc(z)


def p_win(y, wins):
    if not wins:
        return 0.0
    return sum(1 for w in wins if w <= y) / len(wins)


def main():
    by, dropped = load()
    print("剔除离群 %d 局: %s" % (len(dropped), dropped))
    out = {}
    for m, cfg in MODES.items():
        box = sorted(by[m]["box"])
        wins = sorted(by[m]["win"])
        med = st.median(box)
        sig = st.pstdev([math.log(x) for x in box])
        mean = sum(box) / len(box)
        max_x = int((cfg["cap"] - cfg["a"]) / cfg["b"])
        rows = []
        print("\n=== %s  n=%d  箱值中位 %.0f 万  σlog %.3f  P10 %.0f  P90 %.0f  均值 %.0f 万"
              % (cfg["label"], len(box), med, sig,
                 med * math.exp(-1.2816 * sig), med * math.exp(1.2816 * sig), mean))
        print(" X   出价Y   成本Y+F   中标率  盈利概率  中标盈利  期望净收益")
        for x in range(0, max_x + 1):
            y = cfg["a"] + cfg["b"] * x
            cost = y + cfg["fee"]
            pw = p_win(y, wins)
            pp = p_box_gt(cost, med, sig)
            pb = pw * pp
            ev = -cfg["fee"] + pw * (mean - y)
            rows.append(dict(x=x, y=y, cost=cost, pw=pw, pp=pp, pb=pb, ev=ev))
            print("%3d %7.0f %8.0f %7.2f %8.2f %8.2f %10.0f" % (x, y, cost, pw, pp, pb, ev))
        best_pb = max(rows, key=lambda r: r["pb"])
        best_ev = max(rows, key=lambda r: r["ev"])
        print(" 最大「中标且盈利」: X=%d (出价 %.0f) = %.3f" % (best_pb["x"], best_pb["y"], best_pb["pb"]))
        print(" 最大期望净收益    : X=%d (出价 %.0f) = %.0f 万" % (best_ev["x"], best_ev["y"], best_ev["ev"]))
        out[m] = dict(label=cfg["label"], fee=cfg["fee"], a=cfg["a"], b=cfg["b"], cap=cfg["cap"],
                      n=len(box), med=med, sig=sig, mean=mean,
                      wins=wins, box=box, rows=rows,
                      best_pb=best_pb, best_ev=best_ev)
    json.dump({m: {k: v for k, v in o.items() if k != "rows"} for m, o in out.items()},
              open("data/bid_prob.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("\nsaved data/bid_prob.json")


if __name__ == "__main__":
    main()
