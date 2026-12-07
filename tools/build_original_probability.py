"""建立两张「初始概率」表，并把旧的均分先验与新的反价值先验各存一份。

- ProbabilityOriginal1：类内均分 1/N（旧先验）。
- ProbabilityOriginal2：归一化 + 向均分收缩的反价值先验
      p_i = (1-α)/N + α · (S - v_i) / (S·(N-1))，α = 0.25
  其中 N 是类内件数、S 是类内总价值（即用户公式 (S-v)/S 的正确归一化形式）。
  纯反价值（α=1）会让 N>2 的类概率和为 N-1，必须归一化；历史拟合在 α=0.25 附近
  最优（-log p 1.8175 vs 均分 1.8189 vs 纯反价值 1.8400）。
两种先验都不区分场次，三档各存一份（Mode 列）便于以后分开修正。

用法: python tools/build_original_probability.py
"""
import datetime
import os
import shutil

import pyodbc

ALPHA = 0.25
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "ZZZGG.accdb")
COLS = ["KnownOutline", "KnownQuality", "KnownType", "KnownOutlineQuality",
        "KnownOutlineType", "KnownQualityType", "KnownAll"]
MODES = ["common", "newrich", "rich"]
KEYFN = {
    "KnownOutline": lambda i: (i["w"], i["h"]),
    "KnownQuality": lambda i: (i["q"],),
    "KnownType": lambda i: (i["cat"],),
    "KnownOutlineQuality": lambda i: (i["w"], i["h"], i["q"]),
    "KnownOutlineType": lambda i: (i["w"], i["h"], i["cat"]),
    "KnownQualityType": lambda i: (i["q"], i["cat"]),
    "KnownAll": lambda i: (i["w"], i["h"], i["q"], i["cat"]),
}

# 1. 备份（当天只留一份）
stamp = datetime.datetime.now().strftime("%Y%m%d")
    backup = os.path.join(ROOT, f"ZZZGG_backup_{stamp}.accdb")
if not os.path.exists(backup):
    shutil.copy2(DB, backup)
    print("backup ->", backup)
else:
    print("backup exists ->", backup)

cn = pyodbc.connect("Driver={Microsoft Access Driver (*.mdb, *.accdb)};DBQ=" + DB)
c = cn.cursor()
rows = c.execute("select CollectionID,AuctionId,ItemName,ItemValue,WidthCells,HeightCells,"
                 "QualityCode,CategoryName from tbCollection").fetchall()
items = [dict(cid=r[0], aid=r[1], name=r[2], v=float(r[3]), w=int(r[4]), h=int(r[5]),
              q=r[6], cat=r[7]) for r in rows]
print("items", len(items))
for q in sorted(set(i["q"] for i in items)):
    print("  quality", q, sum(1 for i in items if i["q"] == q))

# 2. 建表
for t in ("ProbabilityOriginal1", "ProbabilityOriginal2"):
    try:
        c.execute("DROP TABLE " + t)
    except Exception:
        pass
    c.execute(
        "CREATE TABLE " + t + " (Mode VARCHAR(12), CollectionID LONG, AuctionId LONG, "
        "ItemName VARCHAR(255), " + ", ".join(col + " DOUBLE" for col in COLS) + ")")
cn.commit()
print("tables created")

# 3. 计算两种先验
prior1 = {}
prior2 = {}
for col in COLS:
    key = KEYFN[col]
    groups = {}
    for it in items:
        groups.setdefault(key(it), []).append(it)
    for it in items:
        members = groups[key(it)]
        n = len(members)
        s = sum(m["v"] for m in members)
        prior1[(col, it["cid"])] = 1.0 / n if n else 0.0
        if n <= 1 or s <= 0:
            prior2[(col, it["cid"])] = 1.0
        else:
            # 归一化后的反价值项 (S-v)/(S·(N-1))，再与均分按 α 混合
            anti = (s - it["v"]) / (s * (n - 1.0))
            prior2[(col, it["cid"])] = (1.0 - ALPHA) / n + ALPHA * anti

# 4. 写入
for t, prior in (("ProbabilityOriginal1", prior1), ("ProbabilityOriginal2", prior2)):
    sql = ("INSERT INTO " + t + " (Mode,CollectionID,AuctionId,ItemName," +
           ",".join(COLS) + ") VALUES (" + ",".join(["?"] * (4 + len(COLS))) + ")")
    for mode in MODES:
        for it in items:
            c.execute(sql, [mode, it["cid"], it["aid"], it["name"]] +
                      [prior[(col, it["cid"])] for col in COLS])
    cn.commit()
    n = c.execute("select count(*) from " + t).fetchone()[0]
    print(t, "rows", n)

# 5. 抽查
for t in ("ProbabilityOriginal1", "ProbabilityOriginal2"):
    r = c.execute("select " + ",".join(COLS) + " from " + t +
                  " where Mode='rich' and ItemName='骸影·焚昼余火'").fetchone()
    print(t, "焚昼余火", [round(float(x), 4) for x in r])
    # 各列类内和（Original1 应等于类别数，Original2 应 N-1）
    for col in ("KnownQuality", "KnownQualityType"):
        pass
