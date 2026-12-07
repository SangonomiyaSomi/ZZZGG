"""用全部历史结算重算 tbBlindBox 的 K / LogSigma / MedianBox / SampleCount。

识别率提升后（v1.2.5），「整箱 ÷ 识别基准价」的比值明显收敛：
common 1.07、newrich 1.11、rich 1.13，三场几乎一致——场次不再是一个倍数。

用法: python tools/update_blindbox.py
"""
import os
import shutil
from datetime import datetime

import pyodbc

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")

PARAMS = {
    "common": (1.067, 0.054, 279500, 18),
    "newrich": (1.113, 0.128, 2955500, 13),
    "rich": (1.134, 0.160, 6283600, 24),
}

backup = os.path.join(ROOT, "ZZZGG_backup_" + datetime.now().strftime("%Y%m%d_%H%M%S") + ".accdb")
shutil.copy2(DB, backup)
print("备份 ->", backup)

conn = pyodbc.connect(
    "Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
cur = conn.cursor()
now = datetime.now().strftime("%Y-%m-%d %H:%M")
for mode, (k, sigma, median, n) in PARAMS.items():
    cur.execute(
        "update tbBlindBox set K=?, LogSigma=?, MedianBox=?, SampleCount=?, UpdatedAt=? "
        "where ModeId=?",
        k, sigma, median, n, now, mode)
conn.commit()

for row in cur.execute("select ModeId,K,LogSigma,MedianBox,SampleCount from tbBlindBox order by ModeId"):
    print(row)
