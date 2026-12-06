import json, sys
from PIL import Image, ImageDraw

ROOT = r"D:\Somi\OneDrive\Documents\Deepseek Harness\Workspace\Vibe Coding\ZZZGG"
CASES = [
    ("settle-20261206-042413", 7, 6, r"assets\images\4360030_玉米布摆件.png"),
    ("settle-20261206-055741", 2, 8, r"assets\images\4333511_基础异体刃·格挡.png"),
    ("settle-20261206-042413", 8, 5, r"assets\images\4333514_高阶异体刃·格挡.png"),
    ("settle-20261206-044448", 6, 8, "assets\\images\\412021113_潮生玦佩\u200b.png"),
    ("settle-20261206-050729", 3, 6, r"assets\images\4360029_番茄布摆件.png"),
    ("settle-20261206-042413", 7, 6, r"assets\images\4150001_适性符.png"),
]

H = 300
pad = 12
rows = []
for stem, col, row, iconfile in CASES:
    with open(f"{ROOT}\\data\\history\\{stem}.json", encoding="utf-8") as f:
        data = json.load(f)
    it = next(i for i in data["items"] if i["col"] == col and i["row"] == row)
    b = it["bbox"]
    img = Image.open(f"{ROOT}\\data\\history\\{stem}.png").convert("RGB")
    cell = img.crop((b["x"], b["y"], b["x"] + b["w"], b["y"] + b["h"]))
    sc = H / cell.height
    cell = cell.resize((max(1, int(cell.width * sc)), H), Image.NEAREST)

    ic = Image.open(f"{ROOT}\\{iconfile}").convert("RGBA")
    bb = ic.getbbox()
    ic = ic.crop(bb)
    bg = Image.new("RGBA", ic.size, (90, 90, 90, 255))
    ic = Image.alpha_composite(bg, ic).convert("RGB")
    s2 = H / ic.height
    ic = ic.resize((max(1, int(ic.width * s2)), H), Image.LANCZOS)

    label = f"{stem[-6:]} {col},{row} {it['spanCols']}x{it['spanRows']}"
    r = Image.new("RGB", (cell.width + ic.width + pad * 3, H + 26), (30, 30, 30))
    r.paste(cell, (pad, 20))
    r.paste(ic, (pad * 2 + cell.width, 20))
    d = ImageDraw.Draw(r)
    d.text((pad, 4), label, fill=(200, 200, 200))
    d.text((pad * 2 + cell.width, 4), iconfile.split("_")[-1], fill=(200, 200, 200))
    rows.append(r)

W = max(r.width for r in rows)
total = sum(r.height + pad for r in rows) + pad
out = Image.new("RGB", (W, total), (30, 30, 30))
y = pad
for r in rows:
    out.paste(r, (0, y))
    y += r.height + pad
out.save(f"{ROOT}\\tests\\eval\\viz1.png")
print("saved", out.size)
