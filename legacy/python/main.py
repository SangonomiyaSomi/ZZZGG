"""命令行入口：截图 → 识别板面 → 估值。

用法：
    python main.py tests/shot_auction.png
    python main.py 截图.png --db 另一个库.accdb
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

import cv2
import numpy as np

from app import db
from app.valuation import Observation, advice, estimate_board
from app.vision.board import find_grid
from app.vision.tiles import PlacedItem, analyze_board

QUALITY_NAMES = {"C": "C 级", "B": "B 级", "A": "A 级", "S": "S 级", "Z": "Z 级"}


def to_observations(items: list[PlacedItem]) -> list[Observation]:
    """识别结果 → 估值用的观察。轮廓未知（虚线框）时不带尺寸约束。"""
    out: list[Observation] = []
    for it in items:
        out.append(Observation(
            quality=it.quality,
            width=it.span_cols if it.outline_known else None,
            height=it.span_rows if it.outline_known else None,
            note=f"c{it.col}r{it.row}",
        ))
    return out


def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
    except Exception:
        pass

    ap = argparse.ArgumentParser(description="绝区零赌神·盲盒估值")
    ap.add_argument("image", help="局内拍卖界面截图")
    ap.add_argument("--db", default=db.DEFAULT_DB, help="Access 数据库路径")
    ap.add_argument("--safety", type=float, default=0.8, help="建议出价 = 期望 × safety")
    args = ap.parse_args(argv)

    image_path = Path(args.image)
    if not image_path.exists():
        print(f"找不到截图：{image_path}")
        return 2

    bgr = cv2.imread(str(image_path))
    if bgr is None:
        print(f"读不出图片（中文路径请确认）：{image_path}")
        return 2

    print(f"截图：{image_path.name}  {bgr.shape[1]}×{bgr.shape[0]}")
    pool = db.load_items(args.db)
    hues = db.load_quality_hues(args.db)
    print(f"藏品池：{len(pool)} 件；品质色相：" + "，".join(f"{k}={v:.0f}°" for k, v in hues.items()))

    grid = find_grid(bgr, cols=12, rows=10)
    print(f"网格：原点 ({grid.x0:.1f}, {grid.y0:.1f})  格距 {grid.pitch_x:.2f}×{grid.pitch_y:.2f}")

    board = analyze_board(bgr, grid, hues)
    if not board.items:
        print("没识别到任何藏品块。")
        return 1

    observations = to_observations(board.items)
    estimates = estimate_board(pool, observations)
    rows = sorted(zip(board.items, estimates), key=lambda t: (t[0].row, t[0].col))

    print()
    print(f"{'位置':<8}{'轮廓':<7}{'品质':<6}{'候选':<6}{'期望价值':>12}{'区间':>26}  备注")
    print("-" * 92)
    for it, est in rows:
        size = f"{it.span_cols}×{it.span_rows}" if it.outline_known else "未知"
        q = it.quality or "?"
        rng = f"{est.low:,.0f} ~ {est.high:,.0f}" if est.candidates else "-"
        note = ""
        if not it.outline_known:
            note = "虚线框"
        if est.uniform and est.candidates:
            note = (note + " 爆率未录").strip()
        print(f"c{it.col}-{it.row:<5}{size:<7}{q:<6}{len(est.candidates):<6}"
              f"{est.expected:>12,.0f}{rng:>26}  {note}")

    totals = advice(estimates, safety=args.safety)
    print("-" * 92)
    print(f"整箱期望价值   {totals['expected']:>14,.0f}")
    print(f"保守估值(30%)  {totals['conservative']:>14,.0f}")
    print(f"建议最高出价   {totals['bid_cap']:>14,.0f}   （期望 × {args.safety:.2f}）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
