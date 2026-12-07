"""建 tbBlindBox 表并写入三档盲盒价值模型参数。

参数来自 data/history 39 局真实结算的留一法拟合（tools/blindbox_model.py）：

    场次        k（真实箱值 ÷ 已识别藏品基准价）   log σ
    common      1.13                              0.23
    newrich     1.44                              0.52
    rich        1.61                              0.25

整箱 P50 = 基准价 × k，P10/P90 = P50 × e^(∓1.2816σ)。
"""
from __future__ import annotations

import glob
import json
import os
import shutil
from datetime import datetime

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")
DRIVER = "Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=%s;"

ROWS = [
    # ModeId, K, LogSigma, MedianBox, SampleCount
    ("common", 1.13, 0.23, 282100.0, 12),
    ("newrich", 1.44, 0.52, 2955500.0, 8),
    ("rich", 1.61, 0.25, 5826900.0, 19),
]


def main() -> None:
    backup = os.path.join(ROOT, f"ZZZGG_backup_{datetime.now().strftime('%Y%m%d_%H%M%S')}.accdb")
    shutil.copy2(DB, backup)
    print(f"备份 -> {backup}")

    con = pyodbc.connect(DRIVER % DB)
    con.autocommit = True
    cur = con.cursor()

    try:
        cur.execute("DROP TABLE tbBlindBox")
        print("已删除旧表")
    except pyodbc.Error:
        pass

    cur.execute(
        "CREATE TABLE tbBlindBox ("
        "ModeId TEXT(20), K DOUBLE, LogSigma DOUBLE, MedianBox DOUBLE,"
        "SampleCount INTEGER, UpdatedAt TEXT(30))"
    )
    print("已建 tbBlindBox")

    import datetime

    now = datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    for mode, k, sigma, median_box, n in ROWS:
        cur.execute(
            "INSERT INTO tbBlindBox (ModeId, K, LogSigma, MedianBox, SampleCount, UpdatedAt)"
            " VALUES (?, ?, ?, ?, ?, ?)",
            mode, k, sigma, median_box, n, now,
        )

    cur.execute("SELECT ModeId, K, LogSigma, MedianBox, SampleCount FROM tbBlindBox ORDER BY ModeId")
    for row in cur.fetchall():
        print(row)
    con.close()


if __name__ == "__main__":
    main()
