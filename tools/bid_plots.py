# -*- coding: utf-8 -*-
"""出价概率图：中标率 / 盈利概率 / 中标且盈利 / 期望净收益。"""
import math
import statistics as st

from PIL import Image, ImageDraw, ImageFont

import bid_prob as bp

BG = (24, 26, 31)
FG = (232, 236, 243)
MUTED = (150, 158, 172)
GRID = (52, 57, 68)
COLOR = {"common": (86, 156, 244), "newrich": (236, 172, 52), "rich": (228, 100, 100)}
FONT = r"C:\Windows\Fonts\msyh.ttc"


def f(sz):
    return ImageFont.truetype(FONT, sz)


def build():
    by, dropped = bp.load()
    out = {}
    for m, cfg in bp.MODES.items():
        box = sorted(by[m]["box"])
        wins = sorted(by[m]["win"])
        med = st.median(box)
        sig = st.pstdev([math.log(x) for x in box])
        mean = sum(box) / len(box)
        rows = []
        for x in range(0, int((cfg["cap"] - cfg["a"]) / cfg["b"]) + 1):
            y = cfg["a"] + cfg["b"] * x
            cost = y + cfg["fee"]
            pw = bp.p_win(y, wins)
            pp = bp.p_box_gt(cost, med, sig)
            rows.append(dict(x=x, y=y, pw=pw, pp=pp, pb=pw * pp,
                             ev=-cfg["fee"] + pw * (mean - y)))
        out[m] = dict(rows=rows, med=med, sig=sig, mean=mean, n=len(box),
                      best_pb=max(rows, key=lambda r: r["pb"]),
                      best_ev=max(rows[:17], key=lambda r: r["ev"]))
    return out, dropped


def panel(d, x0, y0, w, h, title, sub, series, key, ymax=1.0):
    top = y0 + 78
    base = y0 + h - 50
    left = x0 + 108
    right = x0 + w - 18
    d.text((x0 + 8, y0 + 2), title, font=f(20), fill=FG)
    d.text((x0 + 8, y0 + 32), sub, font=f(13), fill=MUTED)

    def px(x):
        return left + (right - left) * x / 27.0

    def py(v):
        return base - (v / ymax) * (base - top)

    for k in range(0, 5):
        v = ymax * k / 4
        yy = py(v)
        d.line([(left, yy), (right, yy)], fill=GRID, width=1)
        d.text((left - 66, yy - 8), "%.0f%%" % (v * 100), font=f(13), fill=MUTED)
    for k in range(0, 28, 3):
        d.text((px(k) - 6, base + 10), str(k), font=f(13), fill=MUTED)
    d.text((right - 70, base + 26), "出价档位 X", font=f(13), fill=MUTED)

    for m, v in series.items():
        rows = v["rows"]
        pts = [(px(r["x"]), py(min(r[key], ymax))) for r in rows]
        d.line(pts, fill=COLOR[m], width=3, joint="curve")
        for (qx, qy), r in zip(pts, rows):
            if r["x"] % 5 == 0:
                d.ellipse([qx - 3, qy - 3, qx + 3, qy + 3], fill=COLOR[m])


def main():
    data, dropped = build()
    W, H = 1240, 1500
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    total = sum(v["n"] for v in data.values())
    d.text((28, 12), "不同出价的盈利概率", font=f(27), fill=FG)
    d.text((28, 50), "历史 %d 局（大众 %d / 新贵 %d / 富豪 %d），剔除矛盾局 %d"
           % (total, data["common"]["n"], data["newrich"]["n"], data["rich"]["n"], len(dropped)),
           font=f(14), fill=MUTED)
    d.text((28, 74), "P(中标) = 历史成交价 ≤ 你的出价；P(盈利|中标) = 整箱值 > 出价 + 入场费；P(中标且盈利) = 两者相乘",
           font=f(14), fill=MUTED)

    lx = W - 470
    for i, (m, v) in enumerate(data.items()):
        d.rectangle([lx + i * 158, 112, lx + i * 158 + 14, 126], fill=COLOR[m])
        d.text((lx + i * 158 + 20, 110), "%s %d局" % (bp.MODES[m]["label"], v["n"]), font=f(14), fill=FG)

    panel(d, 12, 140, 1214, 330, "① 中标概率：出价越高越容易抢到",
          "成交价上限：大众 34 万 / 新贵 484 万 / 富豪 1071 万",
          data, "pw")
    panel(d, 12, 480, 1214, 330, "② 若中标，盈利概率：出价越低越稳赚",
          "整箱值 > 出价 + 入场费；入场费：大众 0 / 新贵 5 / 富豪 10 万",
          data, "pp")
    panel(d, 12, 820, 1214, 330, "③ 每局真正「中标且赚钱」的概率（①×②）",
          "峰值就是该场最值得按的出价档；大众 32%@X13、新贵 24%@X14、富豪 14%@X11",
          data, "pb", ymax=0.4)

    # ④ 期望净收益（截断显示 X<=16，y 轴 [-80, 40]）
    x0, y0, w, h = 12, 1160, 1214, 300
    top, base = y0 + 78, y0 + h - 50
    left, right = x0 + 108, x0 + w - 18
    d.text((x0 + 8, y0 + 2), "④ 期望净收益（万/局，入场费每局都付）", font=f(20), fill=FG)
    d.text((x0 + 8, y0 + 32), "只看 X≤16；大众 X=9（20万）+2万/局 · 新贵 X=9（250万）+28万/局 · 富豪 X=10（560万）+6万/局",
           font=f(13), fill=MUTED)

    def px4(x):
        return left + (right - left) * x / 16.0

    def py4(v):
        return base - (max(-80.0, min(40.0, v)) + 80.0) / 120.0 * (base - top)

    for v in (-80, -40, 0, 40):
        yy = py4(v)
        d.line([(left, yy), (right, yy)], fill=GRID if v else (225, 225, 225), width=1)
        d.text((left - 62, yy - 8), "%d" % v, font=f(13), fill=MUTED)
    for k in range(0, 17, 2):
        d.text((px4(k) - 6, base + 10), str(k), font=f(13), fill=MUTED)
    d.text((right - 70, base + 26), "出价档位 X", font=f(13), fill=MUTED)

    for m, v in data.items():
        rows = [r for r in v["rows"] if r["x"] <= 16]
        pts = [(px4(r["x"]), py4(r["ev"])) for r in rows]
        d.line(pts, fill=COLOR[m], width=4, joint="curve")
        b = v["best_ev"]
        d.ellipse([px4(b["x"]) - 5, py4(b["ev"]) - 5, px4(b["x"]) + 5, py4(b["ev"]) + 5], fill=COLOR[m])

    img.save("docs/images/bid_prob.png")
    print("saved docs/images/bid_prob.png")
    for m, v in data.items():
        b = v["best_pb"]
        print("%s: 峰值 中标且盈利 X=%d 出价%.0f万 = %.1f%%；期望最优 X=%d 出价%.0f万 = %+.0f万"
              % (bp.MODES[m]["label"], b["x"], b["y"], b["pb"] * 100,
                 v["best_ev"]["x"], v["best_ev"]["y"], v["best_ev"]["ev"]))


if __name__ == "__main__":
    main()
