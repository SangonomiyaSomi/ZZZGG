import json
import numpy as np
from PIL import Image

ROOT = r"D:\Somi\OneDrive\Documents\Deepseek Harness\Workspace\Vibe Coding\ZZZGG"
CASES = [
    ("settle-20261206-042413", 7, 6, "assets\\images\\4360030_玉米布摆件.png"),
    ("settle-20261206-055741", 2, 8, "assets\\images\\4333514_高阶异体刃·格挡.png"),
    ("settle-20261206-044448", 6, 8, "assets\\images\\412021113_潮生玦佩\u200b.png"),
    ("settle-20261206-050729", 3, 6, "assets\\images\\4360029_番茄布摆件.png"),
    ("settle-20261206-044448", 11, 0, "assets\\images\\412011308_胡子先生.png"),
    ("settle-20261206-052847", 0, 0, "assets\\images\\412011319_银月之饰.png"),
]

for stem, col, row, iconfile in CASES:
    data = json.load(open(f"{ROOT}\\data\\history\\{stem}.json", encoding="utf-8"))
    it = next(i for i in data["items"] if i["col"] == col and i["row"] == row)
    b = it["bbox"]
    img = np.asarray(Image.open(f"{ROOT}\\data\\history\\{stem}.png").convert("RGB")).astype(np.int32)
    cell = img[b["y"]:b["y"] + b["h"], b["x"]:b["x"] + b["w"]]
    h, w = cell.shape[:2]
    k = 8
    border = np.concatenate([
        cell[:k, :k].reshape(-1, 3), cell[:k, -k:].reshape(-1, 3),
        cell[-k:, :k].reshape(-1, 3), cell[-k:, -k:].reshape(-1, 3),
    ])
    bg = np.median(border, axis=0)
    dist = np.sqrt(((cell - bg) ** 2).sum(axis=2))
    fg = dist > 45
    # 去掉细边框：只保留与中心区域相邻的前景
    ys, xs = np.nonzero(fg)
    if len(xs) == 0:
        print(stem, col, row, "no fg"); continue
    # 用中心 60% 区域的投影估计主体范围，避开格子外框
    cx0, cx1 = w // 5, w * 4 // 5
    cy0, cy1 = h // 5, h * 4 // 5
    m = np.zeros_like(fg)
    m[cy0:cy1, cx0:cx1] = fg[cy0:cy1, cx0:cx1]
    ys, xs = np.nonzero(m)
    x0, x1, y0, y1 = xs.min(), xs.max(), ys.min(), ys.max()
    ic = Image.open(f"{ROOT}\\{iconfile}").convert("RGBA")
    ib = ic.getbbox()
    ibw, ibh = ib[2] - ib[0], ib[3] - ib[1]
    print(f"{stem[-6:]} {col},{row} cell={w}x{h} fgbox={x1-x0+1}x{y1-y0+1} at ({x0},{y0}) "
          f"area={fg.mean():.2f} iconbox={ibw}x{ibh} ratio_cell={(x1-x0+1)/(y1-y0+1):.2f} "
          f"ratio_icon={ibw/ibh:.2f}")
