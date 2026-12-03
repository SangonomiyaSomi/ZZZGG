"""盲盒板面网格定位。

游戏里盲盒是一块 12×10 的格子板，不同场次、不同分辨率比例一致。
本模块不依赖固定像素，而是：

1. 先用饱和度找出有颜色的格子（藏品格必然有品质底色）；
2. 这些格子的大小/间距完全一致，于是把它们的左边界、上边界各聚类；
3. 用「所有坐标都落在同一晶格上」反解出 pitch（格距）与原点；
4. 生成 12×10 网格，供后续逐格识别。

这样即使截图分辨率、窗口位置变了，只要板子完整可见就能定位。
"""

from __future__ import annotations

from dataclasses import dataclass

import cv2
import numpy as np

# 板子在整幅截图中的大致比例范围（左侧），用于排除右侧信息栏与顶部 UI
ROI_X = (0.12, 0.64)
ROI_Y = (0.12, 0.95)

# 单个格子内容边长占 pitch 的比例大致在 0.9~1.0，用于过滤误检
MIN_CELL_PX = 40
MAX_CELL_PX = 520


@dataclass
class Grid:
    """板面网格。x0/y0 为第 0 列/第 0 行格子的内容左上角（不含外框）。"""

    x0: float
    y0: float
    pitch_x: float
    pitch_y: float
    cols: int = 12
    rows: int = 10

    @property
    def pitch(self) -> float:
        return (self.pitch_x + self.pitch_y) / 2.0

    def cell_box(self, col: int, row: int, inset: float = 0.0) -> tuple[int, int, int, int]:
        """返回 (x1, y1, x2, y2)，inset 向内收缩的像素数。"""
        x1 = self.x0 + col * self.pitch_x + inset
        y1 = self.y0 + row * self.pitch_y + inset
        x2 = self.x0 + (col + 1) * self.pitch_x - inset
        y2 = self.y0 + (row + 1) * self.pitch_y - inset
        return int(round(x1)), int(round(y1)), int(round(x2)), int(round(y2))

    def cell_center(self, col: int, row: int) -> tuple[int, int]:
        return (
            int(round(self.x0 + (col + 0.5) * self.pitch_x)),
            int(round(self.y0 + (row + 0.5) * self.pitch_y)),
        )

    def to_cell(self, x: float, y: float) -> tuple[int, int]:
        return (
            int(round((x - self.x0) / self.pitch_x - 0.5)),
            int(round((y - self.y0) / self.pitch_y - 0.5)),
        )


def _cluster_1d(values: list[float], tol: float = 2.5) -> list[float]:
    """把相近的坐标合并成一个代表值（同一列/行的格子左边界几乎相同）。"""
    if not values:
        return []
    values = sorted(values)
    groups: list[list[float]] = [[values[0]]]
    for v in values[1:]:
        if v - groups[-1][-1] <= tol:
            groups[-1].append(v)
        else:
            groups.append([v])
    return [float(np.mean(g)) for g in groups]


def _fit_pitch(centers: list[float], pmin: float, pmax: float) -> float:
    """在候选区间内找使所有坐标都贴合同一晶格的 pitch。

    用「相位一致性」判据（圆形方差），与晶格相位无关：
    坐标落在同一晶格上时，exp(i·2π·x/p) 的模长接近 1。
    """
    arr = np.asarray(centers, dtype=np.float64)
    best_p, best_score = None, 1e9
    for p in np.arange(pmin, pmax, 0.01):
        z = np.abs(np.mean(np.exp(1j * 2 * np.pi * arr / p)))
        score = 1.0 - float(z)
        if score < best_score:
            best_score, best_p = score, float(p)
    return float(best_p)


def _fit_offset(centers: list[float], pitch: float) -> float:
    """求晶格相位（圆均值），范围 [0, pitch)。"""
    arr = np.asarray(centers, dtype=np.float64)
    phase = np.angle(np.mean(np.exp(1j * 2 * np.pi * arr / pitch)))
    return float((phase % (2 * np.pi)) / (2 * np.pi) * pitch)


def _choose_origin(centers: list[float], max_edge: float, pitch: float, count: int) -> float:
    """在晶格上挑第 0 行/列的起点。

    板面一定恰好容纳 count 个格子，并且要把所有已识别的格子都包进去。
    在这两个条件下，取最靠右（最贴近观测最小值）的晶格点，避免把整板整体挪偏。
    """
    off = _fit_offset(centers, pitch)
    lo = min(centers)
    k = int(round((lo - off) / pitch))
    base = off + k * pitch
    if base > lo + 1.0:
        base -= pitch
    candidates = [base - j * pitch for j in range(0, count)]
    valid = [c for c in candidates if c <= lo + 1.0 and c + count * pitch >= max_edge - 2.0]
    return max(valid) if valid else base


def find_grid(bgr: np.ndarray, cols: int = 12, rows: int = 10) -> Grid:
    """从截图里定位盲盒板面网格。"""
    h, w = bgr.shape[:2]
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    sat = hsv[:, :, 1].astype(np.float32) / 255.0
    val = hsv[:, :, 2].astype(np.float32) / 255.0

    mask = ((sat > 0.30) & (val > 0.18)).astype(np.uint8) * 255
    mask = cv2.morphologyEx(mask, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))

    n, _lab, stats, _cent = cv2.connectedComponentsWithStats(mask, 8)
    rects = []
    for i in range(1, n):
        x, y, cw, ch, area = stats[i]
        if area < 1500:
            continue
        if not (MIN_CELL_PX <= cw <= MAX_CELL_PX and MIN_CELL_PX <= ch <= MAX_CELL_PX):
            continue
        cx = (x + cw / 2) / w
        cy = (y + ch / 2) / h
        if not (ROI_X[0] <= cx <= ROI_X[1] and ROI_Y[0] <= cy <= ROI_Y[1]):
            continue
        rects.append((float(x), float(y), float(cw), float(ch)))

    if len(rects) < 3:
        raise ValueError(f"只找到 {len(rects)} 个彩色格子，无法定位板面")

    # 剔除尺寸不是「1 格整数倍」的干扰块（左侧玩家头像、UI 高亮等）
    min_w = min(r[2] for r in rects)
    ones = [r[2] for r in rects if r[2] <= min_w * 1.25]
    unit = float(np.median(ones))
    if unit <= 0:
        raise ValueError("单格尺寸估计失败")

    def _is_cell(r) -> bool:
        return (
            abs(r[2] / unit - round(r[2] / unit)) < 0.12
            and abs(r[3] / unit - round(r[3] / unit)) < 0.12
            and 1 <= round(r[2] / unit) <= 6
            and 1 <= round(r[3] / unit) <= 6
        )

    rects = [r for r in rects if _is_cell(r)]
    if len(rects) < 3:
        raise ValueError(f"过滤后只剩 {len(rects)} 个格子，无法定位板面")

    lefts = [r[0] for r in rects]
    tops = [r[1] for r in rects]

    # 格距一定略大于内容边长（中间隔着格子外框），据此限定搜索区间
    pmin = max(unit * 0.995, 20.0)
    pmax = unit * 1.14

    cl = _cluster_1d(lefts)
    ct = _cluster_1d(tops)
    p_col = _fit_pitch(cl, pmin, pmax)
    p_row = _fit_pitch(ct, pmin, pmax)

    max_right = max(r[0] + r[2] for r in rects)
    max_bottom = max(r[1] + r[3] for r in rects)
    x0 = _choose_origin(cl, max_right, p_col, cols)
    y0 = _choose_origin(ct, max_bottom, p_row, rows)

    return Grid(x0=x0, y0=y0, pitch_x=p_col, pitch_y=p_row, cols=cols, rows=rows)
