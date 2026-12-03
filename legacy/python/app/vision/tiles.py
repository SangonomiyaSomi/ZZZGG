"""逐格识别：把板面拆成「藏品块 / 灰色未知块 / 空格」。

识别依据（都来自截图本身）：

- 藏品格有品质底色 → 饱和度高的连通域，尺寸 = 它占的格数；
- 灰色格是「品质未揭示」→ 低饱和度的方块；
- 空格是板面底色 → 接近纯黑的深灰；
- 虚线边框 = 轮廓未揭示（在这张图上由白色虚线表现，先按「实线框即可量尺寸」处理）。

品质只按色相判别，用 tbQuality.InGameHue（局内实测值），不用色卡值。
"""

from __future__ import annotations

from dataclasses import dataclass, field

import cv2
import numpy as np

from .board import Grid

# 色相判别容差（度）。局内实测与标准值最大偏差约 4°，留足余量。
HUE_TOLERANCE = 25.0

MIN_BLOCK_AREA = 1500


@dataclass
class PlacedItem:
    """板面上的一件藏品。"""

    col: int
    row: int
    span_cols: int
    span_rows: int
    quality: str | None          # None = 品质未知（灰格）
    hue: float | None = None
    outline_known: bool = True   # False = 虚线框，轮廓未揭示
    bbox: tuple[int, int, int, int] | None = None   # (x, y, w, h)，调试用

    @property
    def area_cells(self) -> int:
        return self.span_cols * self.span_rows


@dataclass
class BoardResult:
    grid: Grid
    items: list[PlacedItem] = field(default_factory=list)
    # 12×10 的格子状态矩阵：'item' / 'gray' / 'empty'
    cells: list[list[str]] = field(default_factory=list)

    def occupied_cells(self) -> int:
        n = 0
        for row in self.cells:
            for c in row:
                if c != "empty":
                    n += 1
        return n


def _hue_distance(a: float, b: float) -> float:
    d = abs(a - b) % 360.0
    return min(d, 360.0 - d)


def match_quality(hue: float, quality_hues: dict[str, float], tol: float = HUE_TOLERANCE) -> str | None:
    best, best_d = None, 1e9
    for code, ref in quality_hues.items():
        d = _hue_distance(hue, ref)
        if d < best_d:
            best, best_d = code, d
    return best if best_d <= tol else None


def _median_hsv(region_bgr: np.ndarray) -> tuple[float, float, float]:
    hsv = cv2.cvtColor(region_bgr, cv2.COLOR_BGR2HSV)
    h = hsv[:, :, 0].astype(np.float32) * 2.0          # OpenCV H: 0~180 → 0~360
    s = hsv[:, :, 1].astype(np.float32) / 255.0
    v = hsv[:, :, 2].astype(np.float32) / 255.0
    keep = (s > 0.20) & (v > 0.15)
    if keep.sum() < 10:
        keep = np.ones_like(s, dtype=bool)
    # 色相取圆均值，避免 0/360 附近跳变
    ang = np.deg2rad(h[keep])
    mh = np.rad2deg(np.arctan2(np.sin(ang).mean(), np.cos(ang).mean())) % 360.0
    return (float(mh), float(np.median(s[keep])), float(np.median(v[keep])))


def _center_crop(bgr: np.ndarray, x: int, y: int, w: int, h: int, ratio: float = 0.5) -> np.ndarray:
    rw, rh = max(1, int(w * ratio)), max(1, int(h * ratio))
    cx, cy = x + w // 2, y + h // 2
    x1, y1 = max(0, cx - rw // 2), max(0, cy - rh // 2)
    return bgr[y1:y1 + rh, x1:x1 + rw]


def analyze_board(
    bgr: np.ndarray,
    grid: Grid,
    quality_hues: dict[str, float],
) -> BoardResult:
    result = BoardResult(grid=grid, cells=[["empty"] * grid.cols for _ in range(grid.rows)])
    _detect_colored(bgr, grid, quality_hues, result)
    _detect_gray(bgr, grid, result)
    for it in result.items:
        it.outline_known = not _is_dashed_border(bgr, grid, it)
    return result


def _detect_colored(bgr: np.ndarray, grid: Grid, quality_hues: dict[str, float],
                    result: BoardResult) -> None:
    h, w = bgr.shape[:2]
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    sat = hsv[:, :, 1].astype(np.float32) / 255.0
    val = hsv[:, :, 2].astype(np.float32) / 255.0

    mask = ((sat > 0.30) & (val > 0.18)).astype(np.uint8) * 255
    mask = cv2.morphologyEx(mask, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))

    n, _lab, stats, _cent = cv2.connectedComponentsWithStats(mask, 8)

    px, py = grid.pitch_x, grid.pitch_y
    for i in range(1, n):
        x, y, cw, ch, area = stats[i]
        if area < MIN_BLOCK_AREA:
            continue
        cx_norm = (x + cw / 2) / w
        cy_norm = (y + ch / 2) / h
        if not (0.10 <= cx_norm <= 0.66 and 0.10 <= cy_norm <= 0.96):
            continue

        span_c = max(1, int(round((cw + 4.0) / px)))
        span_r = max(1, int(round((ch + 4.0) / py)))
        # 块中心减去半个跨格数 → 块的左上格（Span=1 时等价于 center-0.5）
        col = int(round((x + cw / 2 - grid.x0) / px - span_c / 2.0))
        row = int(round((y + ch / 2 - grid.y0) / py - span_r / 2.0))
        if not (1 <= span_c <= 6 and 1 <= span_r <= 6):
            continue
        if not (0 <= col < grid.cols and 0 <= row < grid.rows):
            continue
        if col + span_c > grid.cols or row + span_r > grid.rows:
            continue

        crop = _center_crop(bgr, x, y, cw, ch, 0.45)
        hue, s, v = _median_hsv(crop)
        quality = match_quality(hue, quality_hues)

        result.items.append(
            PlacedItem(col=col, row=row, span_cols=span_c, span_rows=span_r,
                       quality=quality, hue=hue, bbox=(x, y, cw, ch))
        )
        for rr in range(row, row + span_r):
            for cc in range(col, col + span_c):
                result.cells[rr][cc] = "item"

def _detect_gray(bgr: np.ndarray, grid: Grid, result: BoardResult) -> None:
    """灰色块 = 品质未揭示。用连通域检测，避免被块内的图标打断。"""
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    sat = hsv[:, :, 1].astype(np.float32) / 255.0
    val = hsv[:, :, 2].astype(np.float32) / 255.0

    # 实测：板面底色 V≈0.086 / S≈0（22,22,22）；灰块 V≈0.471 / S≈0（120,120,120）。
    # 取 V∈(0.30, 0.70)、S<0.10，两个都会落空，只留下灰块（外框白色 V≈0.9 被排除）。
    gray = ((sat < 0.10) & (val > 0.30) & (val < 0.70)).astype(np.uint8) * 255

    # 剔除已识别的彩色块，防止把藏品内部的深色图标算作灰块
    occupied = np.zeros_like(gray)
    for it in result.items:
        x1, y1, _x2, _y2 = grid.cell_box(it.col, it.row)
        _x3, _y3, x4, y4 = grid.cell_box(it.col + it.span_cols - 1, it.row + it.span_rows - 1)
        occupied[y1:y4, x1:x4] = 255
    gray[occupied > 0] = 0

    # CLOSE 不能开大：最左列的灰块紧贴板面外框，9×9 会把中间的白线填掉，
    # 灰块被并进板面外框的大连通域（bbox 覆盖整板）而丢失。
    gray = cv2.morphologyEx(gray, cv2.MORPH_CLOSE, np.ones((3, 3), np.uint8))
    gray = cv2.morphologyEx(gray, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))

    px, py = grid.pitch_x, grid.pitch_y
    n, _lab, stats, _cent = cv2.connectedComponentsWithStats(gray, 8)
    for i in range(1, n):
        x, y, cw, ch, area = stats[i]
        if area < 0.45 * px * py:
            continue
        span_c = max(1, int(round((cw + 4.0) / px)))
        span_r = max(1, int(round((ch + 4.0) / py)))
        if not (1 <= span_c <= 6 and 1 <= span_r <= 6):
            continue
        col = int(round((x + cw / 2 - grid.x0) / px - span_c / 2.0))
        row = int(round((y + ch / 2 - grid.y0) / py - span_r / 2.0))
        if not (0 <= col < grid.cols and 0 <= row < grid.rows):
            continue
        if col + span_c > grid.cols or row + span_r > grid.rows:
            continue
        if any(result.cells[rr][cc] == "item"
               for rr in range(row, row + span_r)
               for cc in range(col, col + span_c)):
            continue
        result.items.append(PlacedItem(col=col, row=row, span_cols=span_c, span_rows=span_r,
                                       quality=None, hue=None, bbox=(x, y, cw, ch)))
        for rr in range(row, row + span_r):
            for cc in range(col, col + span_c):
                result.cells[rr][cc] = "gray"


def _is_dashed_border(bgr: np.ndarray, grid: Grid, item: PlacedItem) -> bool:
    """轮廓是否未揭示。

    虚线外框沿边线是「亮—暗」周期条纹（例：242→182→235→241→140→239→135），
    实线外框亮度平坦（229→229→229→229）。逐边统计暗段（低于 0.8×均值）：
    虚线边 = 暗段 ≥3 且暗像素占比 ≥0.18；色块渐变可能占比很高但只有 1 段，
    所以段数是主判据。命中边数 ≥2，或单边占比 ≥0.40（强信号），判虚线。
    """
    x1, y1, _x2, _y2 = grid.cell_box(item.col, item.row)
    _x3, _y3, x4, y4 = grid.cell_box(item.col + item.span_cols - 1, item.row + item.span_rows - 1)
    h, w = bgr.shape[:2]
    x1, y1, x4, y4 = max(0, x1), max(0, y1), min(w, x4), min(h, y4)
    if x4 - x1 < 12 or y4 - y1 < 12:
        return False

    val = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)[:, :, 2].astype(np.float32) / 255.0
    mx = max(4, int((x4 - x1) * 0.10))
    my = max(4, int((y4 - y1) * 0.10))

    def dark_stats(line: np.ndarray) -> tuple[int, float]:
        if line.size < 12:
            return 0, 0.0
        mean = float(line.mean())
        if mean < 0.05:
            return 0, 0.0
        dark = line < 0.8 * mean
        runs = int(np.count_nonzero(np.diff(dark.astype(np.int8)) == 1))
        if dark[0]:
            runs += 1
        return runs, float(dark.mean())

    best_ratio = 0.0
    hits = 0
    # 取样偏移 3~5px：格线在 cell_box 边界上，紧贴边界（1px）会落到块外的
    # 板面底色上（mean≈0.1），暗段判定随即失效并误报虚线。
    for d in (3, 4, 5):
        runs, ratio = max(
            dark_stats(val[y1 + d, x1 + mx:x4 - mx]),
            dark_stats(val[y4 - d, x1 + mx:x4 - mx]),
            key=lambda t: (t[0] >= 3, t[1]),
        )
        if runs >= 3 and ratio >= 0.18:
            hits += 1
            best_ratio = max(best_ratio, ratio)
    for d in (3, 4, 5):
        runs, ratio = max(
            dark_stats(val[y1 + my:y4 - my, x1 + d]),
            dark_stats(val[y1 + my:y4 - my, x4 - d]),
            key=lambda t: (t[0] >= 3, t[1]),
        )
        if runs >= 3 and ratio >= 0.18:
            hits += 1
            best_ratio = max(best_ratio, ratio)
    return hits >= 2 or best_ratio >= 0.40
