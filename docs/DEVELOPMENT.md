# ZZZGG · 绝区零「赌神」盲盒估价器

> 给《绝区零》拍卖玩法做的一个截图识别 + 估值工具。盯着游戏画面，自动识别盲盒板面上每件藏品的品质和轮廓，算出这一箱大致值多少钱。
>
> 项目代号 **ZZZGG**（Zenless Zone Zero Gambling God）。

数据库文件：`ZZZGG.accdb`（Microsoft Access 2016+ 格式，结构版本 3.0）
数据来源：`dukezzz-pages-test-codex-pages-test\docs\auction-catalog.json`（图鉴站开源数据 v3.4.0）
现状：**355 件藏品已入库**，图片 355 张，品质/类型/轮廓/价值全部就绪，爆率留空等程序计算。

配套脚本：

| 脚本 | 作用 |
|---|---|
| `build\create_db.ps1` | 重建空库（结构 + 字典 + 配置），`-Force` 会清空数据 |
| `tools\import_auction.py` | 从图鉴仓库导入全部藏品 + 导出 PNG 图标，幂等可重跑 |
| `tools\read_db.py` | Python 读取示例 + 数据体检 |

---

## 1. 目录结构

```
ZZZGG\
├─ ZZZGG.accdb                     数据库本体
├─ .gitignore
├─ src\                      WinUI3 界面（最终形态，输出 ZZZGG.exe）
│  ├─ ZZZGG.csproj
│  ├─ Core\                        识别/估值引擎（C#）
│  ├─ Services\                    多语言、设置、概率、统计
│  ├─ Pages\                       主界面 / 图鉴 / 局内 / 设置
│  └─ languages\                   外挂语言包 zh-CN / zh-TW / en-US / ja-JP
├─ legacy\python\                  早期 Python 原型（不参与发布，留作参考）
│  ├─ main.py                      单张截图 → 估值表
│  ├─ live.py                      实时截图 → 悬浮窗
│  └─ app\                         读库 / 估值 / 抓屏 / 视觉
├─ tests\                          样本截图（识别回归用例）
├─ assets\
│  ├─ images\                      藏品图片 355 张 PNG（导入时自动生成，7.1 MB）
│  └─ types\                       类型图标 PNG 6 个（文件名 = 类型名，模板匹配用）
├─ dukezzz-pages-test-codex-pages-test\   图鉴站源码（数据源，约 950 MB，已 gitignore）
├─ build\
│  └─ publish.ps1                  一键发布（单文件 + 复制 languages）
├─ tools\
│  ├─ create_db.ps1                重建表结构
│  ├─ import_auction.py            导入器
│  └─ read_db.py                  读取示例 + 体检
└─ README.md                      本说明
```

---

## 2. 数据从哪来

图鉴站作者把站点开源后，藏品数据在 `docs\auction-catalog.json`，每条对应游戏里的一件藏品：

| 游戏字段 | 数据库字段 | 说明 |
|---|---|---|
| `id` | `AuctionId` | 游戏内唯一 ID，如 `4150001` |
| `name` / `nameEn` | `ItemName` | 中文名，最长 15 字 |
| `variantLabel` | `VariantLabel` | 只有「哲款 / 铃款」两种，22 件有；其余为空 |
| `price` | `ItemValue` | 300 ~ 4,000,000 |
| `size`（如 `2×1`） | `WidthCells` / `HeightCells` | 拆成两个整数 |
| `rarity`（1~5） | `QualityCode` | 1=C 2=B 3=A 4=S 5=Z |
| `category` | `CategoryName` | 6 大类之一 |
| `description` | `ItemDesc` | 描述文本 |
| `icon` | `IconSource` | 原路径，留作追溯 |
| — | `ImageFile` | 导入时用 PIL 转成 `{id}_{名称}.png` 存进 `assets\images\` |

导入命令（图鉴更新后重跑即可，按 `AuctionId` 覆盖写，不会重复）：

```
python tools\import_auction.py
```

导入器同时会做三件事：升级表结构（幂等）、导出/更新图片、写入 `tbSettings` 配置。

### 两个数据特点，程序必须知道

1. **重名**：11 组藏品同名，只在「款式」上区分（哲款 / 铃款，ID 前缀 `4120111` vs `4120211`），图标也不同。所以唯一索引建在 `(ItemName, VariantLabel)` 上，不能只按名称唯一。
2. **共用图标**：10 组藏品图标完全相同（如「高阶武备 Lv.40 / Lv.50」同图不同名、不同 size），所以图片文件名必须带 ID，不能只用名字。

### 动态图

图鉴里 171 个物品是动态图，实现方式是**精灵表逐帧播放**（`docs\assets\items\manifest.json`：8 列 × 8 行、256×256 每帧、24fps、可分多段）。355 件拍卖藏品里真正有动画的是 **42 件（S 级 14 件、Z 级 28 件）**，已标在 `IsAnimated`。

数据库只存静态首帧。程序做图像识别时，S/Z 级要对 `IsAnimated=True` 的件放宽匹配阈值（或者干脆不靠图标认 S/Z，直接靠颜色认品质）。

---

## 3. 五分钟上手

### 3.1 打开数据库

双击 `ZZZGG.accdb`。库里没有宏代码，不会弹安全警告。等你做完第 10 节的窗体（含 VBA），再打开会出黄色警告条，点 **「启用内容」**，否则图片预览不生效。

### 3.2 认识对象

| 对象 | 作用 |
|---|---|
| `tbCollection` | **主表**，一条记录 = 一件藏品，99% 的时间在这里 |
| `tbQuality` | 品质字典：C/B/A/S/Z + 参考色 + 色卡色相 + 局内色相 |
| `tbCategory` | 类型字典：6 大类 + 图标文件名 |
| `tbSettings` | 程序配置（箱子规格、爆率口径、结构版本） |
| `qryCollection` | 视图，把宽高拼成 `3x2` 显示，只读 |

### 3.3 录入一条新藏品（图鉴还没收录的）

1. 双击 `tbCollection` 打开数据表视图，滚到最后一行（行首 `*`）。
2. 填：**名称**（必填）、**图片文件**、**价值**、**宽/高**、**品质/类型**（下拉）、**爆率**（留空）。
3. 切到下一行自动保存。

> 名称重复会直接报错。同名不同款时，把「款式」填上（哲款/铃款），就不算重复。

---

## 4. 表结构

### tbCollection（主表）

| 字段名 | 标题 | 类型 | 说明 |
|---|---|---|---|
| CollectionID | ID | 自动编号 | 主键 |
| AuctionId | 游戏ID | 长整型 | 唯一，来自图鉴 `id` |
| ItemName | 名称 | 短文本 100 | 必填，配合款式唯一 |
| VariantLabel | 款式 | 短文本 10 | 哲款/铃款，可空 |
| ImageFile | 图片文件 | 短文本 255 | 只存文件名 |
| ItemValue | 价值 | 货币 | 游戏内价值 |
| WidthCells | 宽(格) | 整型 | 1~99 |
| HeightCells | 高(格) | 整型 | 1~99 |
| QualityCode | 品质 | 短文本 1 | 外键 → tbQuality |
| CategoryName | 类型 | 短文本 20 | 外键 → tbCategory |
| DropRate | 爆率 | 双精度 | **先验概率**，见第 8 节 |
| ItemDesc | 描述 | 长文本 | 图鉴原文 |
| IconSource | 图标原路径 | 短文本 255 | 追溯用 |
| IsAnimated | 动态图 | 是/否 | 42 件为是 |
| Notes | 备注 | 长文本 | 自由记录 |
| UpdatedAt | 更新时间 | 日期/时间 | 默认 `Now()` |

索引：`idxNameVariant`（名称+款式，唯一）、`idxAuctionId`（游戏ID，唯一）、`idxQuality`、`idxCategory`。

### 为什么轮廓拆成两列

程序要算面积、比对形状，`3x2` 文本没法直接算。物理上存两个整数，`qryCollection` 里拼回 `3x2` 给人看。

### 字典表

- `tbQuality`：C/B/A/S/Z + `ColorHex`（参考色）、`HueDeg`（色卡色相）、`InGameHue`（局内实测色相）、`ColorName`。
- `tbCategory`：6 类型 + `IconFile`（如 `珠宝饰品.png`，图标在 `assets\types\`）。

加新品质/类型要连程序里规则一起改，先跟我说。

---

## 5. 图片

库里**不存图片本体，只存文件名**，图片在 `assets\images\`。这样库文件只有几 MB，Python 直接读图，备份轻。

命名规则：导入器生成的是 `{AuctionId}_{名称}.png`，保证唯一。手工补录就按 `藏品名称.png` 放，冲突再加后缀。

规格：正方形、256~512 px、PNG。图鉴给的原图 193 张 PNG + 162 张 WebP，导入器统一转成 RGBA PNG（动图取首帧）。

---

## 6. 品质颜色 / 类型图标 / 局内识别规则

程序要从截图里认出「这格什么品质、什么类型」，标准值都进库了。

### 6.1 品质颜色

| 品质 | 颜色 | 参考色 | 色卡色相 | 局内实测色相 |
|---|---|---|---|---|
| C | 绿 | #379C71 | 154° | **133°** |
| B | 蓝 | #3578CE | 214° | **211°** |
| A | 紫 | #9554C6 | 274° | **271°** |
| S | 金 | #E1AA37 | 41° | **40°** |
| Z | 红 | #ED1E2A | 357° | **358°** |

**程序只按色相判别，且必须用 `InGameHue` 列，不能用 `HueDeg`。** 理由：

- 局内格子底色被压暗 30~50%，RGB 全变，色相基本不变。
- 但色卡和局内的色相也有差：绿 154°→133°（差 21°，最明显），蓝 214→211、紫 274→271、金 41→40、红 357→358。用色卡值判别绿色会漏。
- 结算界面有流动白条、动态边框、整张动图，**绝对不要在结算界面取色**。

识别流程：

1. 取格子中心区域像素 → 转 HSV；
2. 丢弃空格：`S < 25%` 或 `V < 15%`；
3. 色相与上表比，差 ≤ 25° 命中；多个接近取最近；
4. 一格多件叠放时按面积占比取主导色。

### 6.2 局内格子状态（截图里看到的三种）

| 画面 | 含义 | 程序怎么处理 |
|---|---|---|
| 实心彩色格 | 品质、轮廓都已知 | 取色定品质 + 取外框尺寸定轮廓 |
| **实心灰格** | 品质未知 | 灰色 S≈0，不参与品质筛选 |
| **白色虚线外框** | 轮廓未知 | 虚线是画上去的，不参与轮廓筛选 |

两种未知可以叠加（既灰又虚线）。**只有实线彩色外框的格子才能直接量出宽×高**；灰色无边框的格子也可能是「轮廓已知、品质未知」，量得出尺寸。

### 6.3 类型图标

`tbCategory.IconFile` → `assets\types\<类型名>.png`。程序用模板匹配（多档缩放）找图标。图标是透明底 PNG，匹配前先合成到深色底。

### 6.4 游戏改版

改版调色/换图标只改库：颜色改 `ColorHex`/`HueDeg`/`InGameHue`，图标替换 `assets\types\` 下 PNG。程序读库现算，不改代码。

---

## 7. 盲盒箱规格

- 三种场次（大众/新贵/富豪）箱子都是 **12 列 × 10 行 = 120 格**。
- 但**不是每局都填满**：用户实测遇到过只有 **96 格**的「穷盲盒」。所以格子数是个变量，估值时不能假设 120。
- 结算界面会显示「盲盒价值」= 箱内所有藏品价值总和（例：4,944,100），与成交价独立（例：花费 3,237,000，收益 +1,707,100）。

相关配置在 `tbSettings`：`BoxColumns=12`、`BoxRows=10`、`BoxCells=120`、`BoxMinCells=96`。

> 这意味着估值本质是**组合问题**：已知部分格子 → 候选藏品集合收缩 → 估总量，而不是估单件。

---

## 8. 爆率：存什么、程序怎么用

这一节最容易理解错。

### 8.1 不存「条件下概率」

现象：知道「2×3 / Z级 / 音像文件」后候选只剩 2 件（400 万、150 万），但不是 50/50。
这不是某件藏品的固有数 —— 线索有 1/2/3 种、共 8 种组合，每种组合下同一件藏品的概率都不同。给每件存 8 个概率不可能，也录不完。

### 8.2 存「先验爆率」，条件概率交给程序

`DropRate` = 这件藏品在所有盲盒中出现的概率（绝对口径，全库之和 ≈ 1）。
程序拿到线索后归一化：

```
候选集 S = {满足已知线索的藏品}
P(i | S) = DropRate_i / Σ(j∈S) DropRate_j
估值     = Σ(i∈S) P(i|S) × ItemValue_i
```

例：候选 2 件，价值 400 万 / 150 万，爆率填 `0.7` / `0.3`

- 正确：`0.7×400 + 0.3×150 = 325 万`
- 平分：`0.5×400 + 0.5×150 = 275 万`（差 50 万，就是容易犯的错）

只知道「Z级」时候选变成几十件，同一个公式自动重算 —— 这就是「知道 1/2/3 种信息都能估」的原理。

### 8.3 口径必须统一

所有藏品用同一把尺子：**占全库的比重**。检验：全库 `DropRate` 相加 ≈ 1。

**不要填「组内条件概率」。** 反例：A 组填 0.9/0.1，Z 组填 0.7/0.3。只知轮廓时跨组比较，Z 级那件被当成 0.3 的相对权重，但它本来稀有得多，真实权重可能只有 0.03 —— 整体估值会系统性偏高。

### 8.4 单位与录入

- 单位（`0.7` 还是 `70` 表示 70%）写在 `tbSettings.DropRateUnit`，程序照它换算。**目前是「待定」，等你确认。**
- 程序算出来之前，`DropRate` 一律留空，不要手填。
- `python tools\read_db.py` 会打印全库爆率总和，检查口径有没有跑偏。

---

## 9. 做一个能看图的录入窗体（推荐）

1. **创建 → 窗体向导**，表选 `tbCollection`，全部字段 → 布局「纵栏式」→ 标题「藏品录入」。
2. 设计视图里：把「图片文件」文本框拉窄，右边留空位。
3. **控件 → 图像**，画 3cm × 3cm 方框，控件名改 `imgPreview`，控件来源留空。
4. 窗体标题右键 → 属性 → 事件 → 成为当前 → `...`，粘贴：

```vba
Private Sub Form_Current()
    Dim p As String
    p = CurrentProject.Path & "\assets\images\" & Nz(Me.ImageFile, "")
    If Len(Me.ImageFile & "") > 0 And Dir(p) <> "" Then
        Me.imgPreview.Picture = p
    Else
        Me.imgPreview.Picture = ""
    End If
End Sub
```

> 提示「VBA 代码已被禁用」→ 点黄条「启用内容」；仍不行：文件 → 选项 → 信任中心 → 启用所有宏（仅本机自用可接受）。

---

## 10. 批量录入

1. Excel 排好列：`名称 | 款式 | 图片文件 | 价值 | 宽 | 高 | 品质 | 类型 | 爆率 | 备注`
2. 复制数据区。
3. Access 打开 `tbCollection`，光标点到**第一个空行的第一列**，`Ctrl+V`。
4. 别把 `ID`、`游戏ID`、`更新时间` 粘进去。

几百条以上用 外部数据 → Excel → 导入。但 355 件已经导好了，正常不需要手工录。

---

## 11. 日常维护

| 事项 | 做法 |
|---|---|
| 图鉴更新 | 重新 `python tools\import_auction.py`（幂等，按 AuctionId 覆盖） |
| 备份 | 关闭 Access，复制 `.accdb`（OneDrive 也有版本历史） |
| 文件变大变慢 | 文件 → 信息 → 压缩和修复数据库 |
| 误删恢复 | OneDrive 网页版 → 文件 → 版本历史 |
| 重建结构 | `pwsh -File build\create_db.ps1 -Force` 然后重跑 import（**会清空数据**） |

**库文件别长期放在 OneDrive 实时同步目录**：Access 用 `.laccdb` 锁文件，同步冲突可能损坏库。建议整个 `ZZZGG` 移到 `D:\ZZZGG\` 这类非同步位置。

---

## 12. 程序怎么读

```python
import pyodbc
conn = pyodbc.connect(
    r"Driver={Microsoft Access Driver (*.mdb, *.accdb)};"
    r"DBQ=D:\...\ZZZGG\ZZZGG.accdb;"
)
for name, value, size in conn.execute(
    "SELECT ItemName, ItemValue, OutlineSize FROM qryCollection"
):
    print(name, value, size)
```

**Python 必须 64 位**，与 64 位 ACE 驱动匹配。回写爆率：

```python
conn.execute(
    "UPDATE tbCollection SET DropRate = ?, UpdatedAt = Now() WHERE CollectionID = ?",
    rate, cid,
)
conn.commit()
```

批量回写前先关掉 Access 窗口，否则锁冲突。

体检：

```
python tools\read_db.py
```

会打印箱规格、品质字典（含局内色相）、品质/类型分布、动态图数量、价值范围，并检查缺图、缺价值、轮廓异常、品质非法、类型图标缺失。

---

## 13. 常见坑

- **名称重复**：唯一索引是 `(名称, 款式)` 复合的。同名必须填款式，否则拒绝。
- **下拉选不到**：数据来自字典表，先确认 `tbQuality` / `tbCategory` 有那行。
- **图片不显示**：`ImageFile` 里是不是混进了路径？文件是否真在 `assets\images\`？
- **`.laccdb` 文件**：正常的锁文件，关掉 Access 自动消失。
- **轮廓不是矩形**：当前只支持 `宽×高`。若真有 L 形，要加「形状矩阵」字段。
- **枚举里出现 `×` 符号**：`size` 用的是 U+00D7（乘号），不是字母 x。拆列时按它切。

---

## 14. 程序主体：截图 → 估值

### 14.1 跑起来

```
pip install opencv-python-headless pyodbc
pip install PySide6-Essentials        # 只用实时悬浮窗才需要

python main.py tests\shot_auction.png   # 单张截图，出表格
python live.py                          # 实时悬浮窗，边玩边刷新
python live.py --console                # 实时，但只在控制台输出
```

`main.py` 输出一张表：每块的位置、轮廓、品质、候选数、期望价值、价值区间、备注；末尾给整箱期望、保守估值、建议最高出价。

### 14.2 识别流程（`app\vision\`）

1. **网格定位**：饱和度连通域 → 用最窄块定格宽 → 列/行坐标聚类 → 拟合格距与原点。截图有非等比缩放，横纵格距分开存（样本图 96.20 × 96.81）。
2. **逐块品质**：品质底色取中心 45% 区域的圆均值色相，与 `tbQuality.InGameHue` 比对，容差 ±25°。**不能用色卡色相**：局内渲染会把亮度压暗 30~50%，绿色偏差可达 21°。
3. **灰色格**：`S<0.10 且 V∈(0.30,0.70)`（实测灰块 V≈0.47，板面底色 V≈0.086）。灰格 = 品质未揭示。
4. **虚线框**：沿四条边统计「暗段（低于 0.8×均值）」——虚线边暗段 ≥3 段且占比 ≥0.18，实线边 0~1 段。至少 2 边命中，或单边占比 ≥0.40 判虚线。虚线框 = 轮廓未揭示，估值时**不加尺寸约束**。
5. **占格数**：连通域宽高 ÷ 格距。

### 14.3 估值口径（`app\valuation.py`）

- 候选集 S = 满足已知维度的藏品（品质 / 轮廓 / 类型）。
- 概率：`P(i|S) = DropRate_i / Σ DropRate_j`（先验绝对爆率，候选内重新归一化）。
- 期望：`Σ P(i|S) × ItemValue_i`。
- 爆率尚未录入时（全库为 0）退化为候选内均匀分布，结果会显式标注「爆率未录」。
- 整箱期望 = 板面上各件期望之和（假设各件线索独立，属近似）。

### 14.4 报价建议

- `期望`：长期不赚不亏的出价。
- `保守估值`：按概率累积 30% 分位的价值。
- `建议最高出价 = 期望 × 0.8`（`--safety` 可调）。

### 14.5 校准结果

用 `tests\shot_auction.png`（12×10 板面、21 块）实测：识别 21 块全中，虚线框 3 个（与截图一致）；整箱期望 5,910,519，保守 3,514,050，建议上限 4,728,415——游戏界面给的参考估值是 2,637,300 ~ 11,489,100，落在区间内。

### 14.6 已知限制

- 爆率未录入，目前是均匀分布，候选多的块（如 2×2 灰色块 69 件）区间会非常宽。
- 「一个盲盒装几件」还没确认，程序按板面实际识别的块数逐件求和。
- 类型（战术装备 / 工业物资 …）暂未识别，只用了品质与轮廓。
- 只支持局内拍卖界面；结算界面（BID LOST / 成交）只用于核对，不参与估值。
- 独占全屏（exclusive fullscreen）下系统截不到画面，会得到黑图；把游戏改成「窗口」或「无边框窗口」即可，程序是按整屏找板面的，不要求游戏在固定位置。

### 14.7 实时悬浮窗（`live.py`）

- 窗口置顶、可拖动缩放，约每 0.7 秒抓一次整屏；识别结果不变就不重绘，避免闪烁。
- 「拍卖界面」判定：能拟合出 12×10 网格、板宽占画面 30%~75%、识别到 ≥8 块；不满足就显示「等待拍卖界面」，不会乱报。
- 界面内容：整箱期望价值（大数字）、保守估值、建议上限、每块明细（`c列 r行 轮廓 品质 期望 备注`）。
- 一轮耗时约 0.15 秒（3200×2000 屏：抓屏 0.1 秒 + 识别 0.08 秒），采样间隔够用。
- `F5` 重读数据库；改完爆率后重启窗口即可生效。
- 实时版只做「看到什么就报什么」，不做竞拍出价模拟——出价还是你自己按上限手动输入。

---

## 15. 下一步

1. 录入爆率（`tools\read_db.py` 会校验全库之和是否≈1）——目前估值走均匀分布，候选多的块区间偏宽。
2. 确认「一个盲盒装几件藏品」——若确定是固定件数，可以加「格子容量约束」把互相排斥的候选组合排除掉，估值会再收紧一截。
3. 确认线索是否还有「类型 / 场次」等维度，需要的话在 `Observation` 里加字段（类型可用 6 个图标做模板匹配）。
4. 多截几张不同场次的图做回归测试，确保网格定位在不同分辨率、不同 UI 缩放下都稳。

---

## 16. WinUI3 单文件版（`src\`，最终形态）

Python 版（`main.py` / `live.py`）是算法实验台；**真正交付的是这一版**：一个 124 MB 的单文件 exe，双击即用，界面是 WinUI 3。

### 16.1 产物

```
src\publish\ZZZGG.exe     ← 单文件，x64，双击运行
```

- 运行时依赖系统已装的 **.NET 9 运行时** 与 **Windows App Runtime 1.7**（Win11 一般都有；没有的话装一次即可，exe 本身不内置）。
- 读库还依赖 **64 位 Microsoft Access Runtime** 提供的 `Microsoft.ACE.OLEDB.12.0`（见 README「缺少 Access 驱动怎么办」）。`Core\Database.OpenRead/OpenWrite` 把底层异常归为 `FileMissing / DriverMissing / LoadFailed` 三类并抛 `DatabaseUnavailableException`；界面用 `Services\DatabaseNotice` 统一出四语言提示。缺驱动时首页显示横幅并停用抓屏、图鉴和局内页显示整页提示（可重试、打开官方下载页、返回首页），导入弹窗说明原因，不再静默或闪退。调试时设 `DUKE_ACE_PROVIDER=Microsoft.ACE.OLEDB.99.0` 可在已装驱动的机器上模拟缺驱动。
- 启动约 0.8 秒，内存约 110 MB（OpenCV 原生库占大头）。
- 若想彻底零依赖，把 `ZZZGG.csproj` 里 `WindowsAppSDKSelfContained` 改 `true` 再发布，体积会更大。

### 16.2 怎么用

1. 双击 `ZZZGG.exe`，窗口自动置顶。
2. 打开游戏「赌神」，进入拍卖界面（**窗口模式或无边框窗口**，独占全屏抓不到）。
3. 窗口里自动出现：整箱期望、保守估值、建议上限、每块明细。
4. 画面不变不重绘；线索揭示后数值自动更新。

### 16.3 识别逻辑（C# 与 Python 逐行对应）

| 文件 | 对应 Python | 作用 |
|---|---|---|
| `Core\BoardLocator.cs` | `app\vision\board.py` | 定位 12×10 网格（相位一致性拟合格距，不依赖分辨率） |
| `Core\TileAnalyzer.cs` | `app\vision\tiles.py` | 逐块识别：色彩→品质、灰块→品质未知、虚线框→轮廓未知 |
| `Core\Valuation.cs` | `app\valuation.py` | 候选筛选 + 爆率归一化 + 期望/保守/上限 |
| `Core\Database.cs` | `app\db.py` | 读 Access（ACE 驱动，只读） |
| `Core\ScreenCapture.cs` | `app\live.py` 的抓屏 | BitBlt 抓主屏 |
| `Core\Scanner.cs` | `app\live.py` 的 `read_board` | 串起来 + 界面判定 + 指纹去重 |
| `Core\MaskedMatcher.cs` | —（C# 新增） | 结算页逐块认藏品：图标 alpha 掩码多尺度匹配 + 融合打分 |

回归验证（`tests\cstest`）：用 `tests\shot_auction.png` 跑，结果与 Python 完全一致——21 块、期望 5,910,519、保守 3,514,050、上限 4,728,415。

### 16.3.1 结算页的藏品识别（`MaskedMatcher`，v1.2.0）

拍卖板面的识别在 v1.1 已经够用，**结算页**才是问号重灾区。旧做法 `TemplateMatcher.TryCellPatch` 靠「高饱和底色取色相众数、色相差得远的算图案」来抠图标，在两种情况下直接失效：

1. **金色底 + 金色/黄色图案**（银月之饰、玉米布摆件、太素袍、辟秽散、南瓜杰克、邦哥大……）——图案和底色色相太近，抠出来的框不到 16px，函数返回 false，最终 `ItemScore = 0`、名字为空。历史归档里这类空名块有 17 个。
2. **同形状异色**（祖母绿 / 海蓝宝石、基础/进阶/高阶异体刃·格挡）——勉强抠出图案，但 `CCoeffNormed` 对颜色不敏感，按亮度轮廓打分，排序经常把「形状一样、颜色不同」的另一件排前面，于是出现「名字对了一半但打问号」。

新做法不再抠图，直接用 `assets\images\` 里图标 PNG 的 **alpha 掩码**在格子上做带掩码的模板匹配——图标是游戏资源，和格子里贴的图案同源，掩码只比不透明像素，天然绕开底色问题：

1. 图标缓存：BGRA 取 alpha>40 当掩码，按掩码包围盒收紧，`Dictionary` 缓存（`ConcurrentDictionary`，并行安全）。
2. 边缘加权：图标灰度做 Sobel，幅值 >45 再膨胀 3×3，和「腐蚀一圈的实心掩码」取交集——只比描边和细节，避免大片与底色同色的区域（黄卷轴贴黄底）把假匹配抬到 0.8；边缘像素不足实心区 10% 时退回实心掩码。
3. 多尺度定位：图标长边按 0.35~1.00（步长 0.05）等比缩放，`TM_SqDiff + mask` 找最像的位置，`sim = 1 - RMSE/255`；面积小于格子 15% 的尺度直接跳过（小模板在平坦底色上永远高分，是错认的主要来源）。
4. 窄格子补偿：1×2 格子里游戏会把方形图标纵向拉伸，等比缩放对不上，所以另用「前景包围盒」当锚点做各向异性缩放（0.62~1.05）。
5. 融合打分：`Blend = 0.40·Sim + 0.30·NCC + 0.30·直方图相似度`。NCC 对颜色不敏感、直方图对位置不敏感，两者互补；只看 Sim 时异体刃·格挡会输给适性符（0.7915 vs 0.8050），加了 NCC 后反超（0.7894 vs 0.7577）——这正是「识别对却打问号」的典型。
6. 判定：候选池 ≤10 时阈值 0.58 / 0.45，否则 0.74 / 0.60；≥ 强阈值直接给名字，≥ 弱阈值给「名字?」提示，否则留空。
7. 候选池兜底：`ByQualityAndSize` 严格筛选为空时，改用 `FilterCandidates` 逐级放宽（最多 60 个），不再直接跳过——「一件都对不上」从静默失败变成有输出。

实测（`tools\RecogEval`，34 个有标准答案的块）：**29/34 正确**（28 个直接给出名字 + 1 个「名字?」提示），错 1 个（该条目标注的名字在数据库里不存在），无输出 4 个（3 个是玉米布摆件——1×2 格子里图案只有 30×54 像素、比图标暗一档，像素匹配已到上限）。历史 142 个问号块重放：119 个直接给出名字、20 个给提示、只有 3 个无解。

### 16.3.2 分块修复：大图案 3×3 被切成小块（v1.2.1）

蒲草（3×3、A 品质）这类藏品图案几乎撑满格子，黑色描边把「图案」和「剩下的窄底色」切成两个连通域。`DetectColored` 原来按 `ConnectedComponentsWithStats` 的 label 顺序（左上优先）处理，先扫到的那一小块底色占了 2×2，真正覆盖整个 3×3 的大域被 `BlockOccupied` 判「已占用」丢掉，剩下的格子由 `PatchUncoveredCells` 补成不跑匹配的 1×1，于是一局出现「2×2 + 三个『???』」。修法两条：

1. **按面积从大到小处理连通域**：`comps.Sort((a, b) => b.Area.CompareTo(a.Area))` 之后再走定位/占位，让覆盖整格的域先占位，碎片自然落到 `occupied`。
2. **品质色相改用吸附后的格子框采样**：`DominantHue` 的采样区域从连通域外接框改成 `AlignedBox`（吸附到格线的整格）。连通域可能整个是图案（比如那团绿色草捆），原来会把图案颜色当底色去判品质。

回归（`dotnet run -- --replay`，全量重放 31 局历史截图并走 `Scanner.ReadBoard`）：全部出板、无 NO-BOARD；1261 个归档块重放为 1252 块（9 个碎片合回原格）；完全无名的块 15 个。蒲草在 024611 / 025254 两局都还原成 (1,0) / (4,0) 的 3×3 A，匹配分 0.963 / 0.945。

```powershell
cd tools\RecogEval
dotnet run -- --masked                 # 跑 34 个 GT 块，写 data\_eval_masked.csv
dotnet run -- --questions              # 跑历史问号块，写 data\_eval_questions.csv
dotnet run -- --trace <stem> <col> <row>  # 看某块每个候选的分数
```

匹配是并行的（候选之间互不依赖），一局 40 块约 7 秒；图标只解码一次，第二次识别同一局几乎不花时间。

```powershell
cd tests\cstest
dotnet run -- "..\shot_auction.png"
```

### 16.4 构建

必须用 **Visual Studio 自带的 MSBuild**（.NET SDK 的 MSBuild 缺 PRI 任务，`dotnet build` 会报 MSB4062）：

```powershell
cd src
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" `
    ZZZGG.csproj /t:Restore,Build /p:Configuration=Debug /p:Platform=x64 /v:m

# 发布成单文件
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" `
    ZZZGG.csproj /t:Publish /p:Configuration=Release /p:Platform=x64 `
    /p:PublishDir=$PWD\publish\ /p:RuntimeIdentifier=win-x64 /p:SelfContained=false `
    /p:PublishSingleFile=true /p:IncludeAllContentForSelfExtract=true
```

### 16.5 调试开关

```powershell
$env:DUKE_IMAGE = "D:\...\tests\shot_auction.png"
.\publish\ZZZGG.exe
```

设了 `DUKE_IMAGE` 就不抓屏，改成反复识别这张图——用来验证界面渲染、调参数，不用真开游戏。

### 16.6 还要加的

- 爆率录入后的「按爆率加权」显示（代码已支持，`Uniform=false` 时状态栏会变）。
- 类型识别（6 个类型图标在 `assets\types\`，可做模板匹配）。
- 本局投入、剩余出价次数、提前竞拍提示等玩法信息。

## 17. 界面版：主界面 / 图鉴 / 局内 / 设置

### 17.1 四个页面

| 页面 | 打开方式 | 窗口尺寸 | 内容 |
| --- | --- | --- | --- |
| 主界面 | 启动默认 | 920×720 | 标题、得拍率、累计净收益、最佳单局、三张场次卡（入场费 / 推荐本金 / 匹配）、底部图鉴 |
| 图鉴 | 主界面底部「图鉴」 | 1240×820 | 左：轮廓 / 稀有度 / 类型三级筛选；右：藏品卡片（图标、类型、轮廓、品质、价值）+ 底部「所有藏品平均价值」 |
| 局内 | 点场次卡的「匹配」 | 1010×790 | 左：整箱期望 + 保守 / 上限 + 识别明细；右：稀有度与类型的统计表 |
| 设置 | 右上角「!」 | 760×800 | 语言、强调色、背景色、重置概率、备注、作者、声明 |

窗口始终置顶、可拖动缩放。返回键在局内页左上角，回到主界面。

> 竞拍限购、拍卖任务、角色头像、时装配饰这些游戏内功能没有复刻 —— 对算价没用。

图鉴页的卡片数据全部来自 `ZZZGG.accdb`：图片读 `ZZZGG\assets\images\`，类型小图标读 `assets\types\`。左上角类型、右上角轮廓格数（如 `3×2`）、左下品质色徽章、价值。排序按品质再按价值降序。

「所有藏品平均价值」= 355 件藏品的算术平均，和游戏里那个 364,913.24 是同一个口径。

### 17.2 语言包（外挂 JSON）

`src\languages\` 下 4 个文件：`zh-CN.json`、`zh-TW.json`、`en-US.json`、`ja-JP.json`。发布时会被复制到 `publish\languages\`，**就在 exe 旁边，可以直接改**。

格式是两层嵌套，行为 `ui` / `settings` / `text`，读取时用 `ui.app_title` 这种点号路径：

```json
{
  "ui": {
    "app_title": "绝区零赌神",
    "mode_common": "大众场"
  },
  "settings": { "language": "语言" },
  "text": { "note_text": "老实赚钱，很枯燥吧~" }
}
```

三个区：`ui`（界面文案）、`settings`（设置页）、`text`（备注 / 作者 / 声明）。加新语言只要再放一个 `xx-XX.json`，并把语言代码加进 `Services\I18n.cs` 的 `Available` 与 `Names`。

> 早期版本用的是 `.ini`，但 OneDrive 同步会排除 ini 文件（用户为了挡 `desktop.ini`），语言包传不过去，所以统一改成了 JSON。

缺键时回退到简体中文，再缺就显示键名本身 —— 方便发现漏翻。整个语言文件解析失败时也只是退化成显示键名，不会崩。

### 17.3 颜色怎么改

设置页的颜色**没有取色盘**，只有两个色板做预览，实际靠手动输入：

- **HEX**：接受 `#RRGGBB`、`#RGB`、不带 `#` 的 6 位写法，回车即生效
- **RGB**：三个 0~255 输入框，任一框改完就同步回 HEX

两个方向都会实时刷新色板并写进 `settings.json`，背景色改完连标题栏一起变。输入的 HEX 不合法（长度不对、含非十六进制字符）时直接忽略，不会打断已有配色。

### 17.4 数据文件（都在 `ZZZGG\data\`）

| 文件 | 内容 |
| --- | --- |
| `settings.json` | 语言、强调色、背景色 |
| `stats.json` | 当前场次、对局数、得拍数、累计净收益、最佳单局 |
| `probability.json` | 三场次 × 五品质的期望件数（初始先验 + 游玩修正） |

三个都是 JSON，程序自己读写，玩家不用管。

`probability.json` 初始值：新贵场按全库品质分布（C 1.9 / B 3.2 / A 6.0 / S 7.2 / Z 2.8，约 21 件），大众场没有 Z（硬规则，学习时也会压回 0），富豪场向高档倾斜但 C（绿）仍可能出现。每次从结算界面学到一局，就按 `count = count*(1-w) + 观测*w` 修正（`w = max(0.15, 1/(样本数+2))`），样本越多越信任观测。设置页的「重置概率」会全部推回初始值。

### 17.5 发布

```powershell
.\build\publish.ps1
```

一条命令：关掉旧进程 → 发布单文件 → 把 `languages` 拷到 exe 旁边。产物 `src\publish\ZZZGG.exe`（约 124 MB，体积主要是 `opencv_world4100.dll`）。

> 注意：单文件打包会把 `publish` 目录里已有的 exe 一起吃进去，所以脚本每次先清空 `publish`。

### 17.6 调试开关

| 环境变量 | 作用 |
| --- | --- |
| `DUKE_IMAGE` | 不抓屏，改读这张图，反复识别（调界面/参数用） |
| `DUKE_START` | 启动页：`main` / `catalog` / `auction` / `settings` |
| `DUKE_DB` | 显式指定数据库路径 |

`DUKE_IMAGE` 对主界面的自动跳转也生效：指到结算图启动，程序会自己从主界面跳进局内页、学完这一局。

### 17.7 结算学习与自动跳转

三个页面能自己串起来，不用手点：

1. **主界面盯屏**：每 0.9 秒抓一次屏，只要识别到局内板面或结算板面，就自动切到局内页。
2. **局内页识别**：先按局内布局（板面在左半边）试，失败再按结算布局（板面在右半边）试。两种布局用 ROI（感兴趣区域）区分：局内 `x 12%~44%`，结算 `x 38%~90%`。
3. **结算学习**：识别到结算板面后，统计本局各品质件数与总占格，写进 `probability.json`（`w = max(0.15, 1/(样本数+2))` 的指数滑动平均），状态栏提示「已从结算界面学习 N 件藏品」。
4. **自动回主界面**：局内识别不到板面时，检查画面是不是场次选择界面（见 17.11），是的话在一轮轮询内（≈0.4 秒）切回主界面。刚学完的 12 秒内主界面不会把同一张结算图再抓回来。

结算板面的格宽是 72px（局内是 96px），12 列 × 10 行。**一局不一定装满**：实测最少见过 96 格，也有 62 格的穷盲盒，所以总占格本身是博弈信息，程序会把 `ModeStat.Cells` 一起学。

### 17.8 参考估值 OCR

游戏顶部的 `2,637,300 ~ 11,489,100` 用 Windows 自带的 `Windows.Media.Ocr` 读，不引入第三方 OCR。

- 区域按画面比例取 `x 20%~50%`、`y 10%~22%`，裁出来放大 2 倍再识别（原图字太小会漏）。
- 实测系统里只有 `zh-Hans-CN` 引擎，它会把货币图标读成前导 `0`、逗号读成全角 `，`、字符间插空格。清洗办法：先去掉所有空格，再用 `\d{1,3}(?:[,，]\d{3})+` 抓数字，取最小值当区间下界、最大值当上界。
- 只有画面真的变了（指纹不同）才重新 OCR，避免每 700ms 白跑一次。
- 识别不出来就显示 `—`，不影响其它数字。

### 17.9 类型图标识别

格子里的白色剪影就是类型图标（箱子 / 星形 / 罐子 / T恤 / 花盆 / 文档），和 `assets\types\` 里那 6 张图是同一套形状，只是颜色不同。所以用**轮廓形状匹配**（`cv2.matchShapes` 的 `I1` 方法）而不是彩色模板匹配：

1. 每个块取内缩 14% 的中心区域，灰度 > 120 二值化，3×3 开运算去噪。
2. 取最大外轮廓，面积占裁剪区不到 0.4% 就当作没图标（灰块的品质未知，里面没图标）。
3. 和 6 个模板轮廓比距离，最近的距离 > 0.35 判为认不出。

实测 `shot_auction.png` 的 21 块里认出 19 块（另 2 块是灰块），距离大多在 0.001~0.03，被虚线框切割的两块是 0.20~0.27 但仍判对。认出类型后：

- 局内右侧统计表的「类型」行自动填件数与占格；
- 类型同时作为候选筛选条件参与估值（B 级 2×3 工业物资 → 候选池直接缩到同类）。

**候选池空了怎么办**：如果「品质+类型+尺寸」三重过滤后一件都不剩，说明某条线索认错了（多半是类型），程序会按 尺寸→类型→都放宽 的顺序逐级回退，不会让估值变成 0。

### 17.10 几个交互细节

- **图鉴筛选可多选**：轮廓 / 稀有度 / 类型三组各自独立多选，点一下选中、再点取消；点「全部」清空该组。组之间是「与」关系（稀有度选中 B+A 且类型选中音像文件 → 只显示 B/A 级音像文件）。三组都为空 = 不过滤。
- **手填数据本局内受保护**：统计表里双击改过的「总件数 / 总价值 / 总占格数」，会打上 `ItemsManual / ValueManual / CellsManual` 标记。之后即使盲盒被别的界面遮挡、识别结果变化，程序也**不会**把这些格子改回去。标记在新一局（结算学习完成）时清空。
- **结算弹窗**：学完一局后弹窗显示「本局已记录并学习」，上面三个数：我们的整箱期望、游戏给的真实盲盒价值、盈亏。后两个都用 OCR 读结算界面左侧那两块（「盲盒价值」和「获拍者花费」），盈亏 = 盲盒价值 − 获拍者花费，正数绿色、负数红色。实测 `4,944,100 − 3,237,000 = +1,707,100`，与游戏结算界面显示的获拍者收益一致。
- **表格就地编辑**：点数字直接在格子里改，不再弹窗。进去自动全选旧值（直接打字即可覆盖），回车或点别处提交，Esc 取消。改过的格子本局内不再被识别结果覆盖。
- **离开本局要确认**：局内点左上角返回、或点窗口右上角关闭，都会先弹「确定要离开本局？」，防止误触丢掉一局。

### 17.11 场次自动识别

场次选择界面里，当前选中的那张卡片外圈有一圈黄绿色流动描边（另外两张没有）。程序按画面比例把三张卡片的位置切成三块：

| 场次 | 横向范围 | 纵向范围 |
|---|---|---|
| 大众场 | 14.0% ~ 37.0% | 25.5% ~ 66.0% |
| 新贵场 | 38.6% ~ 61.6% | 同上 |
| 富豪场 | 63.2% ~ 86.2% | 同上 |

在每块里统计符合「色相 50°~100°、饱和度 > 0.45、亮度 > 0.6」的像素数。实测选中那张约 18000 个、没选中的不到 30 个，所以阈值取 1000，超过就是它。

光看黄绿还不够——回合转换的全屏动画里也可能有黄绿色光效，所以加了两道闸：①该区域还得有 ≥6% 的浅灰像素（卡片底色），过场动画不会有一大块浅灰；②连续两帧（≈0.8 秒）都认到同一个场次才采纳，主界面同理。这样单帧误判不会把界面跳走，也不会把场次记歪。

三个样本分别得到 `[18801, 0, 25]`、`[10, 18071, 26]`、`[8, 0, 18238]`（见 `tests\mode_common.png` / `mode_newrich.png` / `mode_rich.png`），三场全部识别正确。识别结果写进 `stats.json` 的 `Mode`，主界面右下角显示「当前场次：xxx」。

代价是一帧约 120 万像素扫描，C# 逐像素 5~10ms，每 0.6 秒跑一次可以忽略。

因为场次是自动的，主界面三张卡片的「匹配」按钮点哪个效果都一样——都进局内界面，用哪个场次的概率由识别结果决定。

### 17.12 还没做的

- **场次自动识别**：已实现，见 17.11。
- **稀有度图标**：表格里目前是色块 + 字母，可以换成游戏原图标。
- **按占格推件数**：现在估值的「整箱期望」只算已识别块，未揭示区域的期望还没算进去。

## 18. 待确认

- 一个盲盒装几件藏品（若固定件数，可给估值加上更硬的约束）。
- 线索是否只有「轮廓 / 品质 / 类型」三类。

## 19. 盲盒估值模型（v1.2.2）

### 19.1 结论先行：真正的信号是「认出哪一件」，不是「几格」

用 `data\history` 里 39 局真实结算（有 `boxValue` 的）回归，得到三条硬结论：

1. **格数几乎不预测价值**：`log(箱值) = a + b·log(格数)` 的 b ≈ 0（大众 −0.07 / 新贵 +0.23 / 富豪 −0.00），残差 σ_log = 0.18 / 0.42 / 0.36。整箱价值与「箱子多大」基本无关，只与「里面有什么」有关。
2. **识别出的藏品基准价才是信号**：把结算时认出的藏品按数据库单价求和，与真实箱值的相关系数 0.76 / 0.90 / 0.83。
3. **旧估值没有预测力**：旧 `expected`（每块候选池期望 × 场次常数）与真实箱值相关性只有 −0.05 / +0.09 / +0.26，cap 覆盖率 64%（理想 P90 ≈ 90%）。

### 19.2 模型

```
真实整箱价值 ≈ Σ(已识别藏品的数据库基准价) × K(场次)
log 残差 ~ N(0, σ²(场次))          →  P10/P90 = P50 × e^(∓1.2816σ)
```

参数存 `ZZZGG.accdb` 的 `tbBlindBox` 表：

| ModeId | K | LogSigma | MedianBox | SampleCount |
|---|---|---|---|---|
| common | 1.13 | 0.23 | 282,100 | 12 |
| newrich | 1.44 | 0.52 | 2,955,500 | 8 |
| rich | 1.61 | 0.25 | 5,826,900 | 19 |

`src\Core\BlindBoxModel.cs` 负责读取与换算（`K` / `UpperFactor` / `LowerFactor` / `Estimate`），读不到表时用同值的内置兜底，老库不会崩。

### 19.3 代码怎么用

- `AuctionPage.KnownValue(item)`：认出 `ItemId` 的格子，价值 = 数据库基准价 × K。
- `AuctionPage.UpdateExpected`：`sum = 已知格真实价值 + 未识别格旧期望 × (1 − 已识别格占比)`。覆盖率 100% 时完全不信池期望——池期望在认出大半之后会系统性偏高（实测局中期望 ÷ 真实值中位 0.61，即高估 1.6 倍）。
- `cap = final × e^(+1.2816σ)`、`conservative = final × e^(−1.2816σ)`，不再拍 0.75 / 1.25。效果：大众场 cap 从「4/12 局超过 40 万」收敛到 92% 覆盖率且不再虚高；富豪场上限覆盖率从 63% 提到 100%。
- `ImportPipeline` 不再用「真实 ÷ 当时估值」调整 `calibration.json` 的 factors（有 `tbBlindBox` 时跳过），避免和新模型的场次倍数双重校准、逐局漂移。

### 19.4 实测效果（39 局留一法 / 混合同一公式）

| 场次 | 旧 expected 中位误差 | 新公式中位误差 |
|---|---|---|
| common | 15.7% | **4.7%** |
| newrich | 51.7% | **32.6%**（σ 大，样本仅 8 局） |
| rich | 51.8% | **15.2%** |

上限覆盖率：大众 91.7%、新贵 100%、富豪 100%（旧 cap 64.1%）。

### 19.5 怎么重新拟合

1. `python tools\make_blindbox_table.py`：重建 `tbBlindBox` 并写入当前参数（备份到 `data\ZZZGG.accdb.bak`）。
2. `python tools\blindbox_model.py`：用最新 `data\history` 重新算 K / σ / 留一误差。
3. `python tools\blindbox_validate.py`：模拟新公式，逐局对比新/旧误差与 cap 覆盖率。
4. `dotnet run --project tools\RecogEval -- --blindbox`：打印程序实际读到的参数，确认表没写错。

样本建议：每档满 30 局后再更新一次参数；同一天里连打多局会高估样本独立性。

### 19.6 导出文件里有什么（v1.2.3）

`data\history\settle-*.json` 和 `data\exports\settle-*.json` 都是 `BuildPayload` 序列化的，结构现在分四段：

1. **顶层**：`exportedAt` / `kind` / `mode`（场次，新增，早期文件只能从 `auction.mode` 读）/ `grid` / `items` / `boxValue` / `winnerCost` / `profit`。
2. **`items`**：每一块的识别结果 + 玩家在**结算界面**的修正（`correctedName` / `correctedQuality`）。
3. **`auction`**（局内界面最后一次稳定板面）：`capturedAt` / `mode` / `refLow` / `refHigh` / `expected` / `conservative` / `cap` / `perCellAvg` / `userCells` / `minCells` / `maxCells` / `cells` / `table`，v1.2.3 起再加：
   - `displayExpected` / `displayConservative` / `displayCap`：界面上实际显示的三档数字（含玩家手填后的结果，和 `expected` 那种「纯算法值」可能不同）；
   - `revealedCells` / `inferredCells` / `totalCells` / `revealRate` / `confidence`（`high`/`mid`/`low`）；
   - `probabilitySource`：`uniform`（按品质均匀）或 `table_weighted`（用了玩家填的表格约束）；
   - `enclosedRegions`：被围住的未知块，如 `["C2x3","C1x1"]`。
4. **`auction.cells`**（逐块）：算法值 `itemId` / `itemName` / `score` / `expected` / `outlineKnown`，v1.2.3 起再加玩家操作痕迹 `userKnown`（勾了「已知」）、`userValue`（手填的期望价）、`outlineOverridden`（手改了轮廓）、`displayValue`（界面上显示的期望价值）。
5. **`auction.table`**（右侧统计表）：`key` / `items` / `value` / `cells` / `avg`，以及 `itemsManual` / `valueManual` / `cellsManual` / `avgManual` + `avgManualValue` —— 标出哪些数字是玩家双击改过的。

注意：快照只在识别结果变化时生成，玩家之后的手填/勾选不会重算它。所以导出前会调用 `RefreshCapture`，把「现在」的玩家输入与界面显示值刷进同一份快照，保证 JSON 记录的是**玩家实际看到的那一屏**。

### 19.7 识别率上来之后重拟合（v1.2.4）

v1.2.4 的识别管线（先补漏格再匹配 + 四角/最近色相兜底 + 相邻碎片合并）把 55 局里没名字的块从 15 个降到 0，于是「整箱 ÷ 识别基准价」这个比值第一次变得干净：

| 场次 | n | K | σ | 中位箱值 | 留一误差 |
|---|---|---|---|---|---|
| common | 18 | 1.067 | 0.054 | 279,500 | 6.0% |
| newrich | 13 | 1.113 | 0.128 | 2,955,500 | 11.6% |
| rich | 24 | 1.134 | 0.160 | 6,283,600 | 16.6% |

基准价与箱值的相关系数 r = 0.977 / 0.983 / 0.923（log 空间 0.974 / 0.964 / 0.904）。

结论变了：**场次不是倍数**。三档的 K 都落在 1.07~1.13，差异来自识别误差而不是游戏机制。场次真正决定的是「能刷出什么藏品」——入门场也能出 Z（`settle-20261207-043406` 就有一件 20 万的 Z），只是箱子里其它东西便宜，整箱仍然只有 36 万。所以「入门场上限 40 万」不是硬规则，而是「入门场的池子凑出 40 万以上很难」。

旧参数（K=1.13/1.44/1.61）是把漏识别造成的低基准价放大后的结果，已用 `tools/blindbox_refit.py` 重算、`tools/update_blindbox.py` 写回 `tbBlindBox`。

### 19.8 玩家手填数据的权重（v1.2.5）

界面上的数字互相影响，但可信度分成三层：

| 层 | 来源 | 权重 |
|---|---|---|
| 玩家层 | 表格填的**整箱总价值** | 0.80（模型占 0.20） |
| 玩家层 | 表格填的**每格平均单价** × 总格数 | 0.85（模型占 0.15，比总价值更直接，所以更重） |
| 玩家层 | 勾「已知」的格子手填价 | 1.00（该格直接用手填值） |
| 模型层 | 表格件数/格数约束 → 蒙特卡洛 P50 | 与基准价模型**等权**（各 0.5） |
| 模型层 | 表格占格/价值 → `TableEstimator` 推断 | 与基准价模型**等权**（各 0.5） |
| 模型层 | 识别出的藏品基准价 × 场次 K + 未识别格期望 | 兜底 |

理由：玩家在同一局里填的数字是局内已知量，数据库里的 K/σ/池子期望是历史猜测。所以旧的「`Math.Max` 取大」「蒙特卡洛直接覆写」都换成了加权融合——玩家填低也会被采纳，填高也不会被模型信息无条件压回去。

三档（保守/期望/上限）：玩家给了整箱值时按该场次的 P10/P90 展开；否则用模型自己的分布（蒙特卡洛的 P10/P90，或 `Valuation.Advice` 的 0.75/1.25）。

### 19.9 修掉「改表格就变成表格总价值」（v1.2.6）

`UpdateTotalsOnly()` 原本是编辑表格单元格后的快捷刷新，里面有一句

```csharp
if (tableValue > 0) ExpectedValue.Text = tableValue.ToString("N0");
```

也就是把「整箱期望」直接设成「表格里所有行 Value 之和」。只要玩家在右侧表格里填了某一行的总价值（比如 B 行），整箱期望立刻变成那一行的值，直到下一次板面刷新才被 `Render` 纠正。这是 v1.1.1 起就有的旧逻辑，v1.2.5 引入加权融合后矛盾才变明显。

现在改为重新走 `UpdateExpected`（分层融合），三档一起刷新。

### 19.10 权重按覆盖度浮动 + 平均单价只认已知数（v1.2.7）

1. **玩家整箱总价值的权重现在跟着「手动行覆盖了多少格」走**：`playerWeight = 0.80 × (0.20 + 0.80 × 手动行格数 / 总格数)`。只填一行时约 0.18，所有行都填时约 0.80。每格平均单价仍固定 0.85（它本身就是整箱单价）。
2. **平均单价列**：只有两种情况显示数字——玩家直接填了平均单价，或者「总价值」与「总件数」都是玩家填的。否则显示 `???`。以前它是 `Value ÷ Items` 自动算的，只要价值或件数有一项来自识别，这个除出来的数就是错的。

## 20. 藏品条件概率表（Probability1/2/3、ProbabilityOriginal1/2）

### 20.1 表结构

`Probability1/2/3` 是三种场次各自的「藏品条件概率」表，每行一件藏品（355 行），列：

`CollectionID, AuctionId, ItemName + 7 个条件列`

条件列对应「格子已知哪些信息」：

| 列 | 已知 | 类 = 同键的藏品集合 |
|---|---|---|
| `KnownOutline` | 轮廓（尺寸） | (宽, 高) |
| `KnownQuality` | 品质 | (品质) |
| `KnownType` | 类型 | (类型) |
| `KnownOutlineQuality` | 轮廓+品质 | (宽, 高, 品质) |
| `KnownOutlineType` | 轮廓+类型 | (宽, 高, 类型) |
| `KnownQualityType` | 品质+类型 | (品质, 类型) |
| `KnownAll` | 全部 | (宽, 高, 品质, 类型) |

**归一化粒度是「类」不是整列**：每类内部概率和为 1，所以整列和 = 类别数（实测 9/5/6/37/40/27/110）。

### 20.2 初始先验的两种方案

- `ProbabilityOriginal1`：类内均分 `1/N`（旧先验）。
- `ProbabilityOriginal2`：反价值先验，先归一化再向均分收缩
  `p_i = (1-α)/N + α · (S - v_i) / (S·(N-1))`，`α = 0.25`。

注意原始公式 `(S - v_i)/S` 在 `N > 2` 时类和为 `N-1`，不是合法概率分布；归一化后的分母是 `S·(N-1)`。

### 20.3 用 83 局历史拟合（`tools/validate_probability.py`、`fit_prior_alpha.py`）

1805 条「知道是哪件」的观测，平均 `-log p`（越小越好）：

| 先验 | -log p |
|---|---|
| 类内均分 | 1.8189 |
| 纯反价值 α=1（归一化后） | 1.8400 |
| 混合 α=0.25 | **1.8175** |
| 反价值幂 0.75（`Valuation.ValueWeights`） | 1.9723 |

结论：类内「价值越低越常见」几乎不存在（类内弹性 b ≈ -0.06，逐类中位 +0.08），纯反价值反而更差；保留方向、收缩到 α≈0.25 才有微弱正收益。跨品质/跨类型层面的「便宜的多」现象已由品质、类型、尺寸这些条件维度吸收。

### 20.4 程序读取与写回（v1.2.8）

阅读链路：

1. `Database.LoadItems` 末尾调 `ConditionTable.Attach(path, items)`：读 `Probability1/2/3`，**先按类归一化**（旧版整列归一化留下的脏值会被这一步自愈），再挂到 `Item.ConditionProbabilities`（场次 → 7 列）。
2. `Valuation.EstimateFor` 在「候选没有爆率」的分支里，用 `ConditionTable.Ratios(candidates, mode, IndexFor(obs))` 取该类相对概率（均值归一到 1），与 `ValueWeights` 相乘后重新归一。
   - 表是均分时 `Ratios` 返回 `null`，结果与旧版**完全一致**（不引入回归）；
   - 表被实战修正后比例偏离 1，单格期望随之偏移，`Uniform` 标记变为 `false`。
   - 场次由 `ConditionTable.Mode` 提供，`AuctionPage.UpdateExpected` 每次刷新时写入 `StatsData.Current.Mode`（Core 层不反向依赖 Services）。
3. 验证：`tools\RecogEval --learn-test` 在数据库副本上写入一次观测，打印「学习前 Uniform=True / 学习后 Uniform=False」并检查全部类 7 列归一。

写回链路：

1. **结算后自动学习**：`AuctionPage.LearnConditionTable` 收集本局可信身份——玩家手动修正的名字（`_settleCorrections`）优先，其次是图案匹配得分 ≥ 0.50 的 `ItemId` —— 在后台线程调 `ConditionTable.Apply(dbPath, pool, hits)`，失败（库被占用/只读）静默跳过。
2. **导入历史学习**：`ImportPipeline.Run` 同样构造 `ConditionTable.Hit`，改为复用 `ConditionTable.Apply`；`correctedName` 优先于 `itemId`，修正名对不上库就跳过，避免污染。
3. `Apply` 的更新公式：类内 Dirichlet 后验 `p = (p0·W + hit) / (W + observed)`，`W` 按类池大小自适应（`clamp(0.5×池, 6, 24)`），见 §20.6；更新后**按类归一**（旧实现是整列归一，粒度错误，已删）。读取时还会先把该表按类归一，避免脏初始值放大。

当前数据库状态：三张表都已按「场次品质先验」灌好（见 §20.6），读取即生效。若要改用 α=0.25 反价值先验或其它先验，用 `tools/` 脚本生成后写回表即可，程序不用改。

备份约定：数据库备份一律命名为 `ZZZGG_backup_YYYYMMDD_HHmmss.accdb`（保留 `.accdb` 扩展名，不要写成 `xxx.accdb.bak`）。

### 20.5 工具

- `tools/build_original_probability.py`：备份 accdb + 重建 `ProbabilityOriginal1/2`。
- `tools/validate_probability.py`：类内先验的 -log p、留一法后验、校准表。
- `tools/validate_probability2.py`：分条件/分场次、类内价值弹性。
- `tools/validate_pool.py`：复刻 `Valuation.FilterCandidates` 的候选池层面比较。
- `tools/fit_prior_alpha.py`：拟合收缩系数 α。
- `tools\RecogEval --learn-test`：在数据库副本上验证「学习 → 写回 → 再估值」闭环。
- `tools\RecogEval --reset-test`：把三张概率表人为打脏（×0.9），调 `ConditionTable.ResetToInitial`，再逐行逐列和 `ProbabilityInitial1/2/3` 比对。

### 20.6 学习参数升级与「重置为初始值」（v1.2.9）

拟合结论（`tools/tune_learning.py`、`tools/tune_quality.py`，留出集平均 -log p）：

| 方案 | 留出集 log-loss |
|---|---:|
| 固定 W=20 | 1.3947 |
| W 自适应 `clamp(0.5×池, 6, 24)` | 1.3353 |
| + 跨场次迁移 γ=0.7 | **1.2489** |
| γ=0.8 / γ=1.0 | 1.2501 / 1.7170（过强，崩溃） |

缺品质场景（模拟品质没认出来）：全局品质先验 2.7743，类内品质先验（α=10）2.7612，再叠加学习 2.3190。所以先验优先按「同尺寸/类型的类内品质构成」灌，全局 `P(品质|场次)` 只作平滑回退。

落地的三件事：

1. **初始快照**：`tools/seed_quality_prior.py` 建 `ProbabilityInitial1/2/3`，内容与 seed 后的三张主表一致（六表各 355 行）。
2. **学习**：`ConditionTable.Apply` 先读三张表、按类归一；对每个目标类把先验和「其他场次同类件的平均分布」按 `0.3/0.7` 混合（`MigrationWeight = 0.7`），再做自适应 W 的 Dirichlet 更新，最后类内归一。
3. **重置**：设置页「将概率重置为初始值」现在除了 `ProbabilityStore.Reset()`（旧 JSON 先验），还会调 `ConditionTable.ResetToInitial(dbPath, pool)`，把 `ProbabilityInitial1/2/3` 原样写回 `Probability1/2/3`，并刷新内存里 `Item.ConditionProbabilities`。

验证：`--reset-test` 输出 `dirty vs initial maxdiff=0.05` → `after reset vs initial maxdiff≈2e-16 / rowwise-diff=0` → `RESET OK`。若没有 `ProbabilityInitial*` 表（老库），重置会跳过数据库部分、只重置 JSON，不会报错。

「重置盈亏比例计数」只调 `StatsData.ResetRates()`：改内存里的 `ExpectedTotal/ConservativeTotal/CapTotal` 及其 wins 计数后写 `data\stats.json`，**不打开数据库、不碰 `Probability1/2/3`**（代码在 `src\Services\StatsData.cs:106`），因此不会影响概率表。

### 20.7 工具补充

- `tools/prob_analysis.py`：按场次时间 75/25 切分，输出校准（Spearman/KL）、留出集 log-loss、学习曲线、偏差最大的类。
- `tools/prob_plots.py`：画品质分布、校准散点、log-loss 对比、偏差 top 类。
- `tools/plot_blindbox.py`：整箱价值分布（对数正态模型 vs 实测直方图）。
- `tools/tune_learning.py` / `tools/tune_quality.py`：学习权重、迁移强度与品质先验的网格对比。

## 21. 场次品质先验（`tools/seed_quality_prior.py`）

### 21.1 为什么要乘场次品质概率

条件列只说明「格子里已知哪些字段」。当条件里**不含品质**时，同一件藏品在不同场次的相对概率并不相同：

    P(藏品 | 条件, 场次) ∝ P(条件 | 藏品) × P(品质 | 场次)

例如「战术装备、2×1 格」这个类里，C 级件在入门场很常见，Z 级件（骸影·焚昼余火之类）几乎没有；到了富豪场，C 级占比明显下降、Z 级才有机会出现。三种场次若用同一套类内概率，入门场会把 Z 级件估得偏高、富豪场把 C 级件估得偏高。

### 21.2 P(品质|场次) 实测（84 局 `data/history/settle-*.json`，按件数）

| 场次 | C | B | A | S | Z | 件数 |
|---|---:|---:|---:|---:|---:|---:|
| 大众场 common | 53.2% | 32.6% | 13.0% | 1.1% | 0.2% | 562 |
| 新贵场 newrich | 25.2% | 28.1% | 31.0% | 14.8% | 0.8% | 829 |
| 富豪场 rich | 18.4% | 15.6% | 38.7% | 23.6% | 3.7% | 1215 |

（84 局、2606 件、`correctedQuality` 优先的统计口径；全库 355 件的品质构成是 C 9.0%、B 15.2%、A 28.5%、S 34.1%、Z 13.2%——不乘场次直接用会严重失真。）

与实测的手感一致：大众场 C 过半、Z 几乎不出现；富豪场 A/S 合计 63%、Z 接近 4%。

### 21.3 写入规则

对 `Probability1/2/3`（分别对应 common/newrich/rich）的每一列：

- 含品质的列（`KnownQuality`、`KnownOutlineQuality`、`KnownQualityType`、`KnownAll`）：类内已经是同品质，保持均分 `1/n`；
- 不含品质的列（`KnownOutline`、`KnownType`、`KnownOutlineType`）：类内按 `P(品质|场次)` 分配，同品质内再均分；
- 每列按类归一到 1（`seed_quality_prior.py` 写完会校验，异常数为 0）。

写完后程序读取即生效：`ConditionTable.Ratios` 返回的类内比例不再等于 1，`Valuation.EstimateFor` 会把它乘到价值权重上。例如「2×1 战术装备」的 `KnownOutline` 列，`微创药剂(C)` 在 common 是 0.0453、rich 是 0.0084；`传奇武备·命破-Lv.60(Z)` 在 common 是 0.00055、rich 是 0.00226——正好是「入门场 C 常见、富豪场 Z 才有」。

### 21.4 与后续学习的关系

品质先验只是**初始值**。每次结算后 `ConditionTable.Apply` 做的是以当前表为均值的 Dirichlet 更新（`W` 按池大小自适应，`clamp(0.5×池, 6, 24)`），观测会逐渐把某件物品的概率拉向真实频率；先验只决定「起步方向」，不会永久压住数据。先验本身优先用「类内品质构成」（见 §20.6），全局 `P(品质|场次)` 只作平滑回退。

### 21.5 备份

脚本写库前会复制一份 `ZZZGG_backup_YYYYMMDD_HHmmss.accdb`。约定备份名统一为 `ZZZGG_backup_[time].accdb`，不要用 `xxx.accdb.bak` 这类改扩展名的写法。

## 22. 估值排查：为什么信息齐全时反而高估 2 倍（v1.3.0）

### 22.1 现象

富豪场一局 25 件、品质/尺寸全部识别出（`auction.expected = 10,730,353`），实际结算箱值 `boxValue = 5,596,650`——界面期望是实际的 **1.92 倍**。玩家信息越全、越信这个数字，就越容易按上限出价亏钱。

### 22.2 根因（三层叠加）

1. **旧的场次级校准**：`data\calibration.json` 里 `factors = {common 1.037, newrich 2.971, rich 2.092}`，`BuildScale` 把它乘到**每一格**的期望上。这组数是 v1.2.4 之前的粗校准，当时的池期望普遍偏低；识别管线迭代后裸池期望已经接近实际，再乘 2.09 就翻倍。
2. **「认出具体件」也乘系数**：`Estimate.Expected` 原先对 `Only.Value × ValueScale` 同样生效，`KnownValue` 又乘了 `tbBlindBox.K`，已知件也被放大。
3. **概率表在这种局里不参与**：品质已知时 `ConditionTable.Ratios` 在类内是均分，返回 null（`Uniform` 仍为 true），所以「新的概率表」对估价几乎没有影响——用户观察到的「没感觉概率表起作用」是真的。

### 22.3 修复

- `Estimate.Expected`：`Only?.Value` 直接返回基准价，不乘任何系数；只有候选未知时才乘 `ValueScale`。
- `AuctionPage.KnownValue` / `RefreshCapture`：去掉 `× tbBlindBox.K`，认出具体件就是数据库基准价（实测 `boxValue ≈ Σ件值`，ratio≈1.00）。
- `ValueModel.Defaults` 与 `data\calibration.json` 重新拟合：用 `harness --expected` 回放 68 局，算「裸候选池期望 / 结算箱值」的中位比，取倒数：

| 场次 | 回放中位 ratio | 新 factor | 旧 factor |
|---|---:|---:|---:|
| common | 1.133 | 0.883 | 1.037 |
| newrich | 0.701 | 1.427 | 2.971 |
| rich | 0.818 | 1.222 | 2.092 |

- `calibration.json` 加 `version: 2`；读取时 `version < 2` 直接忽略、用新 `Defaults`，避免老用户的旧文件继续生效。`ApplyFactors` 写回时也带 `version: 2`。

### 22.4 验证

- `harness --expected` 输出 `tests\eval\expected.csv`（stem/mode/expected/box/ratio/items），median 校准后各场次中位 ratio ≈ 1.00。
- 识别回归 `harness --masked`：`hit=33 hint=8 wrong=1 none=15 / 57`，与改动前同量级。
- `dotnet build src\ZZZGG.csproj`：0 错误（保留既有 CS8629 警告）。

### 22.5 仍存在的局限（后续可做）

同一 `(品质, 尺寸)` 类的候选池期望只是一个平均值，单局抽到贵件/贱件的波动仍然很大（回放 ratio 的 P25~P75 很宽）。没有认出具体件时，期望再准也只能是「平均」；想继续降低误差，方向是：

1. 识别出更多具体件（`--masked` 还有 15 块 none，都是 1×1 武备/布摆件的近色变体）；
2. 把「上限」从「P90 箱值」改成「建议出价」，并在界面上明确「上限≠期望」，避免玩家按上限出价；
3. 用覆盖率和已知信息量给期望加一个「可信度折扣」，信息越少越保守。

## 23. 单格期望必须不超过候选最高价（v1.3.1）

### 23.1 现象

玩家截图里，S/Z 的 1×1 格子候选只有 3 件日用服饰（最高 105,000、平均 86,666.67），界面期望却是 184,353——**期望大于候选池里的最高价值**，逻辑上不可能。

### 23.2 根因

v1.3.0 把场次校准系数（富豪场 1.222、新贵场 1.427）乘在 `Estimate.Expected` 上。单格期望的定义是 `Σ p_i × v_i`，数学上天然 ≤ `max(v_i)`；乘上 >1 的系数就破坏了这个上界。S/Z 候选少、价值高，放大后区别最明显。

### 23.3 修复

- `Estimate.Expected` / `ValueAt(q)` 不再乘 `ValueScale`，单格期望严格等于「候选池概率加权平均」或「已识别件的数据库基准价」。
- 场次校准只在 `AuctionPage.UpdateExpected` 的整箱层做，而且只乘「没认出来的部分」：

```csharp
var sum = knownSum + unknownSum * (1 - coverage) * ValueModel.ModeFactor(mode);
```

- `EstimateFor` 的 `valueScale` 参数保留但不再写入 `Estimate.ValueScale`（兼容旧调用点）。

### 23.4 结果

- 单格：`期望 ≤ 候选最高价` 恒成立（S/Z 不再出现荒唐数字）。
- 整箱：已识别件用真值、未识别部分按场次校准，校准后各场次中位 `期望/实际 ≈ 1.00` 保持不变。
- 回归：`--masked` hit=33 / none=15 不变；`dotnet build` 0 错误。
