"""读取 ZZZGG.accdb 并做数据体检。

用法：
    pip install pyodbc
    python tools\\read_db.py

要求：64 位 Python（与 64 位 Microsoft Access 驱动匹配）。
"""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DB = ROOT / "ZZZGG.accdb"
IMG = ROOT / "assets" / "images"
TYPES = ROOT / "assets" / "types"

try:
    import pyodbc
except ImportError:
    sys.exit("缺少 pyodbc，请先运行：pip install pyodbc")


def connect() -> "pyodbc.Connection":
    return pyodbc.connect(
        r"Driver={Microsoft Access Driver (*.mdb, *.accdb)};"
        rf"DBQ={DB};",
        autocommit=False,
    )


def main() -> None:
    if not DB.exists():
        sys.exit(f"找不到数据库：{DB}")

    conn = connect()
    cur = conn.cursor()

    total = cur.execute("SELECT COUNT(*) FROM tbCollection").fetchone()[0]
    print(f"藏品总数：{total}\n")

    settings = dict(cur.execute(
        "SELECT SettingKey, SettingValue FROM tbSettings").fetchall())
    print("盲盒箱：{} 列 × {} 行 = {} 格（实测最少出现过 {} 格）\n".format(
        settings.get("BoxColumns", "?"), settings.get("BoxRows", "?"),
        settings.get("BoxCells", "?"), settings.get("BoxMinCells", "?")))

    print("品质字典（局内色相 = 截图中实测值，程序按它判别）：")
    for code, hexv, hue, ingame, cname in cur.execute(
        "SELECT QualityCode, ColorHex, HueDeg, InGameHue, ColorName FROM tbQuality ORDER BY SortOrder"
    ):
        print(f"  {code}  {hexv}  色卡H={hue or 0:3.0f}  局内H={ingame or 0:3.0f}  {cname}")
    print()

    print("品质分布：")
    for code, n in cur.execute(
        "SELECT QualityCode, COUNT(*) FROM tbCollection "
        "GROUP BY QualityCode ORDER BY QualityCode"
    ):
        print(f"  {code or '(未填)':<6} {n:>5}")

    print("\n类型分布：")
    for name, n in cur.execute(
        "SELECT CategoryName, COUNT(*) FROM tbCollection "
        "GROUP BY CategoryName ORDER BY CategoryName"
    ):
        print(f"  {name or '(未填)':<10} {n:>5}")

    animated = cur.execute(
        "SELECT COUNT(*) FROM tbCollection WHERE IsAnimated=TRUE").fetchone()[0]
    variants = cur.execute(
        "SELECT COUNT(*) FROM tbCollection WHERE VariantLabel<>''").fetchone()[0]
    lo, hi = cur.execute("SELECT MIN(ItemValue), MAX(ItemValue) FROM tbCollection").fetchone()
    print(f"\n动态图藏品：{animated}    带款式标记：{variants}")
    print(f"价值范围：{lo:,.0f} ~ {hi:,.0f}    价值合计：{cur.execute('SELECT SUM(ItemValue) FROM tbCollection').fetchone()[0]:,.0f}")

    rate_sum = cur.execute("SELECT SUM(DropRate) FROM tbCollection").fetchone()[0] or 0.0
    print(f"\n爆率总和：{rate_sum:.6g}")
    if rate_sum == 0:
        print("  → 尚未回写（正常，程序算完再填）")
    elif abs(rate_sum - 1) > 0.02:
        print("  → 偏离 1 较多，检查口径是否统一（见 README 第 6 节）")
    else:
        print("  → 口径正常")

    issues: list[str] = []
    missing_rate = 0
    rows = cur.execute(
        "SELECT CollectionID, ItemName, ImageFile, ItemValue, "
        "WidthCells, HeightCells, QualityCode, CategoryName, DropRate "
        "FROM tbCollection ORDER BY CollectionID"
    ).fetchall()

    valid_q = {r[0] for r in cur.execute("SELECT QualityCode FROM tbQuality")}
    valid_c = {r[0] for r in cur.execute("SELECT CategoryName FROM tbCategory")}

    for name, icon in cur.execute("SELECT CategoryName, IconFile FROM tbCategory"):
        if icon and not (TYPES / icon).exists():
            issues.append(f"类型图标缺失：assets/types/{icon}")

    for cid, name, img, value, w, h, q, c, rate in rows:
        tag = f"#{cid} {name!r}"
        if not name:
            issues.append(f"{tag} 名称为空")
        if not value:
            issues.append(f"{tag} 价值未填")
        if not w or not h:
            issues.append(f"{tag} 轮廓未填")
        elif w < 1 or h < 1:
            issues.append(f"{tag} 轮廓非法：{w}x{h}")
        if not q or q not in valid_q:
            issues.append(f"{tag} 品质非法：{q!r}")
        if not c or c not in valid_c:
            issues.append(f"{tag} 类型非法：{c!r}")
        if not rate:
            missing_rate += 1
        if img:
            if "\\" in img or "/" in img:
                issues.append(f"{tag} 图片字段应是文件名，却含路径：{img!r}")
            elif not (IMG / img).exists():
                issues.append(f"{tag} 图片缺失：assets/images/{img}")
        else:
            issues.append(f"{tag} 未填图片")

    print(f"\n体检：{len(issues)} 个待处理项，{missing_rate} 条爆率为空")
    for line in issues[:80]:
        print("  -", line)
    if len(issues) > 80:
        print(f"  …… 其余 {len(issues) - 80} 条略")

    conn.close()


if __name__ == "__main__":
    main()
