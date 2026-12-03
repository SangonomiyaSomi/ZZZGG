"""实时截图识别：常驻截屏 → 判断是否在拍卖界面 → 识别 → 估值。

不依赖游戏窗口句柄，直接全屏抓图再找 12×10 板面，
所以窗口模式、无边框全屏都能用（独占全屏抓不到）。

判断「当前是不是拍卖界面」靠三条，缺一不可：

1. 能拟合出 12 列 × 10 行的网格；
2. 板面宽度占画面宽度的 30%~75%；
3. 识别出至少 8 个藏品块（结算界面、图鉴界面的块数或布局都对不上）。
"""

from __future__ import annotations

import time
from dataclasses import dataclass, field

import cv2
import numpy as np

from . import db
from .valuation import Estimate, Observation, advice, estimate_board
from .vision.board import find_grid
from .vision.tiles import PlacedItem, analyze_board

MIN_ITEMS = 8


@dataclass
class Readout:
    items: list[PlacedItem]
    estimates: list[Estimate]
    totals: dict[str, float]
    signature: tuple = field(default=())

    def rows(self) -> list[tuple[PlacedItem, Estimate]]:
        return sorted(zip(self.items, self.estimates), key=lambda t: (t[0].row, t[0].col))


def _make_signature(items: list[PlacedItem]) -> tuple:
    return tuple(sorted(
        (it.col, it.row, it.span_cols, it.span_rows, it.quality or "?", it.outline_known)
        for it in items
    ))


def read_board(bgr: np.ndarray, pool: list[db.Item], hues: dict[str, float],
               min_items: int = MIN_ITEMS) -> Readout | None:
    """识别一张截图；不是拍卖界面时返回 None。"""
    h, w = bgr.shape[:2]
    try:
        grid = find_grid(bgr, cols=12, rows=10)
    except Exception:
        return None
    if not (0.30 <= 12 * grid.pitch_x / w <= 0.75):
        return None

    board = analyze_board(bgr, grid, hues)
    if len(board.items) < min_items:
        return None

    observations = [
        Observation(
            quality=it.quality,
            width=it.span_cols if it.outline_known else None,
            height=it.span_rows if it.outline_known else None,
            note=f"c{it.col}r{it.row}",
        )
        for it in board.items
    ]
    estimates = estimate_board(pool, observations)
    return Readout(
        items=board.items,
        estimates=estimates,
        totals=advice(estimates),
        signature=_make_signature(board.items),
    )


def grab_screen(region: dict | None = None) -> np.ndarray:
    """抓一帧屏幕，返回 BGR。region 为 mss 的 {left, top, width, height}。"""
    import mss

    with mss.mss() as sct:
        mon = region or sct.monitors[1]
        raw = np.array(sct.grab(mon))          # BGRA
    return cv2.cvtColor(raw, cv2.COLOR_BGRA2BGR)


def format_table(readout: Readout) -> str:
    lines = [
        f"{'位置':<8}{'轮廓':<7}{'品质':<6}{'候选':<6}{'期望价值':>12}  备注",
        "-" * 58,
    ]
    for it, est in readout.rows():
        size = f"{it.span_cols}×{it.span_rows}" if it.outline_known else "未知"
        note = "虚线框" if not it.outline_known else ""
        if it.quality is None:
            note = (note + " 品质未知").strip()
        lines.append(
            f"c{it.col}-{it.row:<5}{size:<7}{it.quality or '?':<6}"
            f"{len(est.candidates):<6}{est.expected:>12,.0f}  {note}"
        )
    t = readout.totals
    lines += [
        "-" * 58,
        f"整箱期望 {t['expected']:>12,.0f}   保守 {t['conservative']:>12,.0f}   "
        f"建议上限 {t['bid_cap']:>12,.0f}",
    ]
    return "\n".join(lines)


def watch(interval: float = 0.7, once: bool = False, region: dict | None = None) -> None:
    """轮询屏幕，界面一变化就打印一次估值。"""
    pool = db.load_items()
    hues = db.load_quality_hues()
    print(f"藏品池 {len(pool)} 件，品质色相 " + " ".join(f"{k}={v:.0f}°" for k, v in hues.items()))
    print(f"每 {interval:.1f}s 截一次屏，Ctrl+C 退出。")

    last = None
    while True:
        try:
            bgr = grab_screen(region)
        except Exception as exc:
            print(f"截屏失败：{exc}")
            return
        readout = read_board(bgr, pool, hues)
        if readout is not None and readout.signature != last:
            print("\n" + "=" * 60)
            print(format_table(readout))
            last = readout.signature
        elif readout is None and last is not None:
            print("（离开拍卖界面）")
            last = None
        if once:
            if readout is None:
                print("当前屏幕没识别到拍卖界面。请把游戏切到拍卖界面再试；"
                      "若游戏是独占全屏，改成「窗口」或「无边框窗口」。")
            return
        time.sleep(interval)
