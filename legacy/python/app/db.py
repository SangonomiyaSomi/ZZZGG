"""读取 Access 数据库里的藏品池与品质字典。

数据库结构见 README 第 7 节；这里只做两件事：

- `load_items()`  把 tbCollection 读成 Item 列表（含爆率）；
- `load_quality_hues()` 读 tbQuality.InGameHue，给截图识别用局内实测色相。
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from functools import lru_cache

import pyodbc

PROJECT_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_DB = os.path.join(PROJECT_DIR, "ZZZGG.accdb")

_DRIVER = "Microsoft Access Driver (*.mdb, *.accdb)"


@dataclass(frozen=True)
class Item:
    """tbCollection 的一行。"""

    auction_id: int
    name: str
    variant: str | None          # 款式（哲款 / 铃款），无则为 None
    quality: str                 # C / B / A / S / Z
    category: str
    width: int                   # 轮廓宽（格）
    height: int                  # 轮廓高（格）
    value: float                 # ItemValue，即藏品价值
    drop_rate: float             # 先验绝对爆率，0~1

    @property
    def area(self) -> int:
        return self.width * self.height

    @property
    def display_name(self) -> str:
        return f"{self.name}·{self.variant}" if self.variant else self.name


def _connect(db_path: str) -> pyodbc.Connection:
    if not os.path.exists(db_path):
        raise FileNotFoundError(f"找不到数据库：{db_path}")
    return pyodbc.connect(f"DRIVER={{{_DRIVER}}};DBQ={db_path};", readonly=True)


def load_items(db_path: str = DEFAULT_DB) -> list[Item]:
    """读出全部藏品。爆率为 NULL 时按 0.0 处理。"""
    sql = """
        SELECT AuctionId, ItemName, VariantLabel, QualityCode, CategoryName,
               WidthCells, HeightCells, ItemValue, DropRate
        FROM tbCollection
        ORDER BY QualityCode, ItemValue DESC
    """
    conn = _connect(db_path)
    try:
        rows = conn.cursor().execute(sql).fetchall()
    finally:
        conn.close()

    items: list[Item] = []
    for auction_id, name, variant, quality, category, w, h, value, rate in rows:
        items.append(Item(
            auction_id=int(auction_id),
            name=str(name),
            variant=str(variant) if variant else None,
            quality=str(quality),
            category=str(category),
            width=int(w),
            height=int(h),
            value=float(value),
            drop_rate=float(rate) if rate is not None else 0.0,
        ))
    return items


@lru_cache(maxsize=4)
def load_quality_hues(db_path: str = DEFAULT_DB) -> dict[str, float]:
    """品质 → 局内实测色相（度）。识别必须用这个，不能用色卡值。"""
    sql = "SELECT QualityCode, InGameHue FROM tbQuality ORDER BY SortOrder"
    conn = _connect(db_path)
    try:
        rows = conn.cursor().execute(sql).fetchall()
    finally:
        conn.close()
    return {str(code): float(hue) for code, hue in rows}


@lru_cache(maxsize=4)
def load_settings(db_path: str = DEFAULT_DB) -> dict[str, str]:
    conn = _connect(db_path)
    try:
        rows = conn.cursor().execute("SELECT SettingKey, SettingValue FROM tbSettings").fetchall()
    finally:
        conn.close()
    return {str(k): str(v) for k, v in rows}
