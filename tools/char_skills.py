"""统计 355 件藏品的 类型×品质 分布，给角色技能评价提供覆盖面数据。"""
import pyodbc
import json
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DB = ROOT / "ZZZGG.accdb"
conn = pyodbc.connect(
    r"Driver={Microsoft Access Driver (*.mdb, *.accdb)};"
    rf"DBQ={DB};"
)
cur = conn.cursor()
cur.execute("SELECT CategoryName, QualityCode, ItemValue, WidthCells, HeightCells FROM tbCollection")
rows = cur.fetchall()

QUAL = ["C", "B", "A", "S", "Z"]
cell = defaultdict(lambda: {"n": 0, "val": 0.0})
cat_tot = defaultdict(lambda: {"n": 0, "val": 0.0})
qual_tot = defaultdict(lambda: {"n": 0, "val": 0.0})
cat_qual = defaultdict(lambda: defaultdict(lambda: {"n": 0, "val": 0.0}))
cell_kind = defaultdict(lambda: defaultdict(int))  # 类型 -> 占格数分布

for cat, q, val, w, h in rows:
    val = float(val or 0)
    cell[(cat, q)]["n"] += 1
    cell[(cat, q)]["val"] += val
    cat_tot[cat]["n"] += 1
    cat_tot[cat]["val"] += val
    qual_tot[q]["n"] += 1
    qual_tot[q]["val"] += val
    cat_qual[cat][q]["n"] += 1
    cat_qual[cat][q]["val"] += val
    if w and h:
        cell_kind[cat][f"{w}x{h}"] += 1

cats = sorted(cat_tot, key=lambda c: -cat_tot[c]["n"])
print("总件数", len(rows))
print("\n=== 各品质 ===")
for q in QUAL:
    d = qual_tot[q]
    print(f"{q}: n={d['n']:3d} ({d['n']/len(rows)*100:5.1f}%) 价值中位≈{d['val']/d['n']/10000:8.1f}万 合计={d['val']/1e8:.2f}亿")
print("\n=== 各类型 ===")
for c in cats:
    d = cat_tot[c]
    print(f"{c}: n={d['n']:3d} ({d['n']/len(rows)*100:5.1f}%) 合计={d['val']/1e8:.2f}亿 平均={d['val']/d['n']/10000:7.2f}万")
print("\n=== 类型×品质 件数 ===")
print("            " + "".join(f"{q:>6}" for q in QUAL) + "   合计")
for c in cats:
    line = "".join(f"{cat_qual[c][q]['n']:>6}" for q in QUAL)
    print(f"{c:<12}{line} {cat_tot[c]['n']:>6}")
print("\n=== 类型×品质 价值(万/件均值) ===")
for c in cats:
    line = "".join(
        f"{(cat_qual[c][q]['val']/cat_qual[c][q]['n']/10000 if cat_qual[c][q]['n'] else 0):>7.1f}" for q in QUAL
    )
    print(f"{c:<12}{line}")
print("\n=== 高价值 S+Z ===")
sz_n = qual_tot['S']['n'] + qual_tot['Z']['n']
print(f"S+Z 共 {sz_n} 件，占 {sz_n/len(rows)*100:.1f}%")
print(f"C+B+A 共 {len(rows)-sz_n} 件")
print("\n=== 每个类型的 S+Z 件数 ===")
for c in cats:
    s = cat_qual[c]['S']['n'] + cat_qual[c]['Z']['n']
    print(f"{c}: S={cat_qual[c]['S']['n']} Z={cat_qual[c]['Z']['n']} 合计={s}")

out = {
    "total": len(rows),
    "cats": {c: dict(cat_tot[c]) for c in cats},
    "quals": {q: dict(qual_tot[q]) for q in QUAL},
    "matrix": {c: {q: dict(cat_qual[c][q]) for q in QUAL} for c in cats},
    "kinds": {c: dict(cell_kind[c]) for c in cats},
}
(ROOT / "tests" / "eval" / "char_skills.json").write_text(
    json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8"
)
print("\nsaved tests/eval/char_skills.json")
