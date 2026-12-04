# -*- coding: utf-8 -*-
"""从 dukezzz 图鉴仓库导入拍卖藏品到「绝区零赌神数据库」（v3）。

做四件事：
1. 升级 tbCollection 结构（加 AuctionId / VariantLabel / ItemDesc / IconSource / IsAnimated，
   并把「名称唯一」改成「名称 + 款式 唯一」，因为哲款/铃款有 11 组同名）。
2. 把图标转成 PNG 缩进 assets\images\，命名 {id}_{名称}.png。
3. 清空表并写入 355 条拍卖藏品。
4. 打印统计与异常。

可重复执行（幂等）。
"""
import json
import shutil
import sys
from datetime import datetime
from pathlib import Path

import pyodbc
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
REPO = ROOT / "dukezzz-pages-test-codex-pages-test" / "docs"
CATALOG = REPO / "auction-catalog.json"
MANIFEST = REPO / "assets" / "items" / "manifest.json"
DB = ROOT / "ZZZGG.accdb"
IMG = ROOT / "assets" / "images"

DRIVER = r"Driver={Microsoft Access Driver (*.mdb, *.accdb)};"


def connect(autocommit=True):
    return pyodbc.connect(DRIVER + f"DBQ={DB};", autocommit=autocommit)


def columns(cur, table):
    cur.execute(f"SELECT * FROM {table} WHERE 1=0")
    return {d[0] for d in cur.description}


def upgrade_schema():
    """加字段、重建索引。Access DDL 必须逐条执行。"""
    conn = connect(autocommit=True)
    cur = conn.cursor()

    # 先清空（原表只有 2 条示例）
    cur.execute("DELETE FROM tbCollection")

    existing = columns(cur, "tbCollection")
    for name, typ in [
        ("AuctionId", "LONG"),
        ("VariantLabel", "VARCHAR(10)"),
        ("ItemDesc", "MEMO"),
        ("IconSource", "VARCHAR(255)"),
        ("IsAnimated", "YESNO"),
    ]:
        if name not in existing:
            cur.execute(f"ALTER TABLE tbCollection ADD COLUMN {name} {typ}")
            print(f"  + tbCollection.{name} {typ}")

    # tbQuality 补「局内色相」：局内渲染比色卡偏色，实测算出的值
    qcols = columns(cur, "tbQuality")
    if "InGameHue" not in qcols:
        cur.execute("ALTER TABLE tbQuality ADD COLUMN InGameHue DOUBLE")
        print("  + tbQuality.InGameHue DOUBLE")

    # 旧唯一索引（ItemName 单独）必须去掉，否则哲款/铃款插不进
    for stmt in (
        "DROP INDEX idxItemName ON tbCollection",
        "DROP INDEX idxNameVariant ON tbCollection",
        "DROP INDEX idxAuctionId ON tbCollection",
    ):
        try:
            cur.execute(stmt)
        except pyodbc.Error:
            pass

    cur.execute("CREATE UNIQUE INDEX idxNameVariant ON tbCollection (ItemName, VariantLabel)")
    cur.execute("CREATE UNIQUE INDEX idxAuctionId ON tbCollection (AuctionId)")
    conn.close()
    print("结构升级完成")


IN_GAME_HUES = {"C": 133.0, "B": 211.0, "A": 271.0, "S": 40.0, "Z": 358.0}


def update_quality_hues():
    conn = connect(autocommit=True)
    cur = conn.cursor()
    for code, hue in IN_GAME_HUES.items():
        cur.execute("UPDATE tbQuality SET InGameHue=? WHERE QualityCode=?", (hue, code))
    conn.close()
    print("局内色相写入：", IN_GAME_HUES)


def export_icons(items):
    IMG.mkdir(exist_ok=True)
    made = skipped = 0
    for it in items:
        src = REPO / it["icon"]
        dst = IMG / f"{it['id']}_{it['name']}.png"
        if dst.exists() and dst.stat().st_mtime >= src.stat().st_mtime:
            skipped += 1
            continue
        im = Image.open(src)
        try:
            im.seek(0)  # 动图 webp 只取第一帧
        except EOFError:
            pass
        im.convert("RGBA").save(dst, "PNG", optimize=True)
        made += 1
    print(f"图标：新转 {made}，已有 {skipped}")


def load_animated_ids(items):
    """返回「有动态图」的 auction id 集合（经 linkedItemId 关联 manifest）。"""
    manifest = json.load(open(MANIFEST, encoding="utf-8"))["items"]
    anim = {k for k, v in manifest.items() if v.get("animation")}
    ids = set()
    for it in items:
        lid = it.get("linkedItemId")
        if lid and str(lid) in anim:
            ids.add(it["id"])
    return ids, len(anim)


def write_rows(items, animated):
    conn = connect(autocommit=False)
    cur = conn.cursor()
    now = datetime.now().replace(microsecond=0)
    sql = """
    INSERT INTO tbCollection
        (ItemName, ImageFile, ItemValue, WidthCells, HeightCells,
         QualityCode, CategoryName, DropRate, Notes, UpdatedAt,
         AuctionId, VariantLabel, ItemDesc, IconSource, IsAnimated)
    VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
    """
    rows = []
    for it in items:
        # 图鉴站的 size 是「行×列」，跟游戏的「宽×高」相反：
        # 实测 Z 级「3×2」那组的总价（11,400,000）对不上，交换后才和游戏一致。
        _rows_, _cols_ = (int(x) for x in it["size"].split("×"))
        w, h = _cols_, _rows_
        rows.append((
            it["name"],
            f"{it['id']}_{it['name']}.png",
            float(it["price"]),
            w, h,
            it["rarityLabel"],
            it["category"],
            0.0,
            "",
            now,
            it["id"],
            it.get("variantLabel") or "",
            it.get("description") or "",
            it["icon"],
            1 if it["id"] in animated else 0,
        ))
    cur.executemany(sql, rows)
    conn.commit()
    conn.close()
    print(f"写入 {len(rows)} 条")


def set_settings():
    conn = connect(autocommit=True)
    cur = conn.cursor()
    rows = [
        ("SchemaVersion", "3.0", "数据库结构版本"),
        ("BoxColumns", "12", "盲盒格子列数（三种场次相同）"),
        ("BoxRows", "10", "盲盒格子行数"),
        ("BoxCells", "120", "满箱格数 = 列 × 行"),
        ("BoxMinCells", "96", "实测最少出现 96 格（穷盲盒）"),
        ("DataSource", "dukezzz 图鉴仓库 auction-catalog.json", "藏品数据来源"),
        ("DataVersion", "3.4.0", "来源数据版本"),
        ("DropRateUnit", "待定", "爆率口径：1=1% 还是 0.01=1%，程序算之前先填"),
        ("QualityColorRule", "按色相(Hue)判别，容差±25度",
         "局内格子底色会被压暗30~50%，RGB不可靠；空格 S<25% 或 V<15%"),
        ("ImageMode", "文件名", "ImageFile 存 assets\images 文件夹下的文件名"),
    ]
    cur.execute("DELETE FROM tbSettings")
    cur.executemany(
        "INSERT INTO tbSettings (SettingKey, SettingValue, Remark) VALUES (?,?,?)", rows)
    conn.close()
    print(f"配置项 {len(rows)} 条")


def main():
    items = json.load(open(CATALOG, encoding="utf-8"))["items"]
    print(f"数据源：{CATALOG.name}  v{json.load(open(CATALOG, encoding='utf-8'))['metadata']['version']}")
    print(f"藏品 {len(items)} 件\n")

    print("① 升级表结构")
    upgrade_schema()

    print("\n② 导出图标")
    export_icons(items)

    print("\n③ 写入数据库")
    animated, anim_total = load_animated_ids(items)
    write_rows(items, animated)
    set_settings()
    update_quality_hues()

    print("\n④ 校验")
    conn = connect(autocommit=True)
    cur = conn.cursor()
    print("  总数:", cur.execute("SELECT COUNT(*) FROM tbCollection").fetchone()[0])
    print("  唯一 AuctionId:", cur.execute(
        "SELECT COUNT(*) FROM (SELECT DISTINCT AuctionId FROM tbCollection)").fetchone()[0])
    print("  动态图标记:", cur.execute("SELECT COUNT(*) FROM tbCollection WHERE IsAnimated=TRUE").fetchone()[0],
          f"（manifest 共 {anim_total} 个动画）")
    print("  价值合计:", cur.execute("SELECT SUM(ItemValue) FROM tbCollection").fetchone()[0])
    print("  缺图:", cur.execute(
        "SELECT COUNT(*) FROM tbCollection WHERE ImageFile IS NULL OR ImageFile=''").fetchone()[0])
    conn.close()

    missing = [it["name"] for it in items if not (IMG / f"{it['id']}_{it['name']}.png").exists()]
    print("  图片文件缺失:", missing or "无")

    total_png = len(list(IMG.glob("*.png")))
    size_mb = sum(p.stat().st_size for p in IMG.glob("*.png")) / 1024 / 1024
    print(f"  images 目录：{total_png} 个 PNG，{size_mb:.1f} MB")


if __name__ == "__main__":
    main()
