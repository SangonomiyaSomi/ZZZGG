# ZZZGG · 绝区零「赌神」盲盒估价器 · 开发文档

> 给《绝区零》拍卖玩法做的一个截图识别 + 估值工具。盯着游戏画面，自动识别盲盒板面上每件藏品的品质、轮廓和类型，算出这一箱大致值多少钱。
>
> 项目代号 **ZZZGG**（Zenless Zone Zero Gambling God）。
>
> **文档基准：v1.3.3（2026-12-20 重整）· 整理：沧海**
>
> 阅读提示：§1–§15 已按当前代码与数据库重写；§16–§24 保留各版本的设计、实验和排障记录，早期参数的取值以标注为准。现行结论看 §4（表结构）、§8（概率）、§20–§21（条件概率细节）、§22–§24（v1.3.x 估值修复）。

- **交付形态**：`src\` 的 WinUI 3 桌面版（x64 单文件 exe）；`legacy\python\` 只是早期原型，不参与发布。
- **数据库**：`ZZZGG.accdb`（Microsoft Access 2016+ 格式，`SchemaVersion=3.0`），355 件藏品、355 张藏品图、6 个类型图标。
- **运行时**：Windows 10/11 x64 + .NET 9 桌面运行时 + Windows App Runtime 1.7 + **64 位 Microsoft Access Runtime**（提供 `Microsoft.ACE.OLEDB.12.0`）。安装与报错处理见 §16.1、§24 和 README。
- **现行概率口径**：三张条件概率表 `Probability1/2/3`，每件藏品有 **7 个条件列**；`ProbabilityInitial1/2/3` 是重置快照。`tbCollection.DropRate` 的旧设计已废弃，当前库中也没有这一列（§8、§20、§21）。

---

## 1. 目录结构

```
ZZZGG/
├─ ZZZGG.accdb                     数据库本体（藏品、字典、模型参数、条件概率）
├─ README.md / README.en.md / README.ja.md
├─ docs/DEVELOPMENT.md             本文档
├─ assets/
│  ├─ images/                      355 张藏品 PNG（文件名 = 数据库 ImageFile）
│  └─ types/                       6 个类型图标 PNG（文件名 = 类型名）
├─ src/                            WinUI 3 交付版（C#）
│  ├─ ZZZGG.csproj
│  ├─ Core/                        抓屏、定位、识别、估值、概率表、盲盒模型、数据库访问
│  ├─ Services/                    设置、主题、多语言、统计、概率 JSON、路径、数据库提示文案
│  ├─ Pages/                       主界面 / 局内 / 图鉴 / 设置
│  └─ languages/                   外挂语言包 zh-CN / zh-TW / en-US / ja-JP
├─ legacy/python/                  早期 Python 原型（不参与发布，仅历史参考）
├─ build/
│  ├─ publish.ps1                  发布单文件到 src\publish\ 并复制 languages
│  └─ release.ps1                  打成可分发的 ZZZGG-<版本>.zip
├─ tools/                          建库/导入、先验种子、概率实验、盲盒拟合、回归工具 RecogEval
└─ data/                           运行时生成（gitignore：settings/stats/probability/calibration/history 等）
```

- `data\` 不在仓库里：新克隆或刚解压的发布包不会带它，第一次运行或首次学习后才会生成。
- 第三方图鉴源码目录、回归截图、评测输出、`src\publish\`、`build\release\` 都不入库（见 `.gitignore`）。
- `tools\` 里的脚本按用途分：建库与导入（`import_auction.py`、`create_db.ps1`）、条件概率（`seed_quality_prior.py`、`validate_probability*.py`、`tune_*.py`、`prob_analysis.py`、`prob_plots.py`）、盲盒价值模型（`blindbox_*.py`、`make_blindbox_table.py`、`update_blindbox.py`、`plot_blindbox.py`）、其它分析与画图。早期脚本不一定跟上了最新表结构，见 §8.4、§11。

---

## 2. 数据从哪来

藏品数据来自 [dotty77/dukezzz-pages-test](https://github.com/dotty77/dukezzz-pages-test) 的开源图鉴（`docs/auction-catalog.json`，`DataVersion=3.4.0`）。本地若保留那份约 950 MB 的源码仓库，目录名是 `dukezzz-pages-test-codex-pages-test/`，已 gitignore。

| 图鉴字段 | 数据库字段 | 说明 |
|---|---|---|
| `id` | `tbCollection.AuctionId` | 游戏内唯一 ID，如 `4150001` |
| `name` / `nameEn` | `ItemName` | 藏品名 |
| `variantLabel` | `VariantLabel` | 「哲款 / 铃款」等区分，其余为空 |
| `price` | `ItemValue` | 数据库基准价（游戏内价值） |
| `size`（如 `2×1`） | `WidthCells` / `HeightCells` | 拆成宽、高两个整数；是宽×高，不是行×列 |
| `rarity`（1~5） | `QualityCode` | 1=C 2=B 3=A 4=S 5=Z |
| `category` | `CategoryName` | 6 大类之一 |
| `description` | `ItemDesc` | 描述文本 |
| `icon` | `IconSource` | 原路径，留作追溯 |
| — | `ImageFile` | 导入时转成 PNG 存到 `assets\images\`，库里只存文件名 |

导入/更新命令（64 位 Python + `pyodbc` + Pillow）：

```powershell
python tools\import_auction.py
```

导入器按 `AuctionId` 幂等覆盖，同时升级旧库缺的列、更新图片和 `tbSettings`。

两个数据特点，程序必须知道：

1. **重名**：同名藏品靠「款式」区分，唯一索引建在 `(ItemName, VariantLabel)`，不能只按名称唯一。
2. **共用图标**：存在不同藏品共用同一图标的情况，所以图片文件名必须带 ID，不能只用名称。

**动态图**：图鉴里的动态物品用精灵表逐帧播放；355 件藏品里带 `IsAnimated=True` 的是 42 件（S 14、Z 28）。数据库只存静态首帧。程序对图案匹配（`MaskedMatcher`）另有阈值与多尺度补偿，见 §16.3.1，不要仅凭“会动”就放弃匹配。

---

## 3. 数据库速览

只使用发布版不需要装完整 Access，只需 64 位 Access Runtime 提供驱动；要手工编辑 `ZZZGG.accdb` 才需要 Access（或通过脚本）。

### 3.1 当前实际对象（2026-12-20 从仓库内 `ZZZGG.accdb` 核对）

| 对象 | 行数 | 作用 |
|---|---:|---|
| `tbCollection` | 355 | **藏品主表**，一行一件；现行列见 §4 |
| `tbQuality` | 5 | 品质字典：C/B/A/S/Z、颜色与色相 |
| `tbCategory` | 6 | 类型字典与图标文件名 |
| `tbSettings` | 10 | 键值配置：`BoxColumns=12`、`BoxRows=10`、`BoxCells=120`、`BoxMinCells=96`、`SchemaVersion=3.0` 等 |
| `tbBlindBox` | 3 | 三档场次的整箱价值模型 `K / LogSigma / MedianBox / SampleCount`（§19） |
| `Probability1/2/3` | 各 355 | **现行条件概率表**：大众 / 新贵 / 富豪三场次各一张，随学习更新 |
| `ProbabilityInitial1/2/3` | 各 355 | 三张现行表的初始快照；设置页「重置概率」从这里写回（§20.6） |
| `ProbabilityOriginal1/2` | 各 1065 | 早期两种先验实验（类内均分、反价值 α=0.25）× 三场次，带 `Mode` 列；**现行程序不读取**（§20.2） |

> 早期文档提到的 `qryCollection` 视图在当前库里不存在；需要宽高字符串时由程序或 SQL 现场拼。
> `tbSettings.DropRateUnit=待定` 是早期 `DropRate` 方案留下的配置项，现行条件概率不使用它。

### 3.2 录入一条新藏品（图鉴还没收录时）

1. 先备份 `ZZZGG.accdb`。
2. 在 `tbCollection` 增加一行：**名称**（必填）、**图片文件**、**价值**、**宽/高**、**品质/类型**，图片放进 `assets\images\`。
3. 不要把「条件概率」当藏品固定属性手填；7 个条件列、初始快照与学习值分别由 `tools\seed_quality_prior.py` 和程序维护（§8、§20）。

---

## 4. 表结构

### tbCollection（主表，15 列，现行库无 `DropRate`）

| 字段名 | 标题 | 类型 | 说明 |
|---|---|---|---|
| CollectionID | ID | 自动编号 | 主键 |
| AuctionId | 游戏ID | 长整型 | 唯一，来自图鉴 `id` |
| ItemName | 名称 | 短文本 100 | 必填，配合款式唯一 |
| VariantLabel | 款式 | 短文本 10 | 哲款/铃款等，可空 |
| ImageFile | 图片文件 | 短文本 255 | 只存文件名，不含路径 |
| ItemValue | 价值 | 货币 | 数据库基准价，游戏内价值 |
| WidthCells | 宽(格) | 整型 | 1~99 |
| HeightCells | 高(格) | 整型 | 1~99 |
| QualityCode | 品质 | 短文本 1 | 外键 → tbQuality |
| CategoryName | 类型 | 短文本 20 | 外键 → tbCategory |
| ItemDesc | 描述 | 长文本 | 图鉴原文 |
| IconSource | 图标原路径 | 短文本 255 | 追溯用 |
| IsAnimated | 动态图 | 是/否 | 42 件为是 |
| Notes | 备注 | 长文本 | 自由记录 |
| UpdatedAt | 更新时间 | 日期/时间 | 默认 `Now()` |

常见索引：`idxNameVariant`（名称+款式，唯一）、`idxAuctionId`（游戏ID，唯一），以及品质、类型上的普通索引。宽高拆成两个整数是为了面积/形状计算；早期 `DropRate` 列已在迁移中移除，程序也不再读写它。

其余表：

- `tbQuality`：`QualityCode / ColorHex / ColorName / HueDeg / InGameHue / SortOrder`。
- `tbCategory`：`CategoryName / IconFile / SortOrder`。
- `tbSettings`：`SettingKey / SettingValue / Remark`，装箱规格、数据来源版本、纯展示性配置。
- `tbBlindBox`：`ModeId / K / LogSigma / MedianBox / SampleCount / UpdatedAt`，§19。
- `Probability1/2/3`、`ProbabilityInitial1/2/3`、`ProbabilityOriginal1/2`：§8、§20。

加新品质/类型要同时看程序里的色相、轮廓、类型规则。

---

## 5. 图片

库中只存文件名，图片本体在 `assets\images\`（当前 355 张 PNG）；`assets\types\` 放 6 张类型图标。导入器生成的藏品图为 RGBA PNG（动图取首帧），文件名 `{AuctionId}_{名称}.png` 保证唯一。程序运行只读这些文件，不回写图片。

---

## 6. 品质颜色 / 类型图标 / 局内识别规则

### 6.1 品质颜色（`tbQuality` 实际值）

| 品质 | 颜色 | 参考色 `ColorHex` | 色卡色相 `HueDeg` | 局内实测 `InGameHue` |
|---|---|---|---|---|
| C | 绿 | #379C71 | 154° | **133°** |
| B | 蓝 | #3578CE | 214° | **211°** |
| A | 紫 | #9554C6 | 274° | **271°** |
| S | 金 | #E1AA37 | 41° | **40°** |
| Z | 红 | #ED1E2A | 357° | **358°** |

**程序用 `InGameHue`，不是色卡 `HueDeg`**：局内底色被压暗 30~50%，RGB 全变但色相基本不变；绿色偏差最大（154°→133°），用色卡值会漏判。实测识别按色相容差匹配（约 ±25°），灰格不参与品质约束；结算界面有白条/动效，**不要在结算动画期间取色**。现行实现见 `Core\TileAnalyzer.cs`、`Core\TypeRecognizer.cs`。

### 6.2 局内格子状态

| 画面 | 含义 | 程序怎么处理 |
|---|---|---|
| 实心彩色格 | 品质、轮廓都已知 | 取色定品质 + 取外框尺寸定轮廓 |
| 实心灰格 | 品质未知 | 灰色 S≈0，不参与品质筛选 |
| 白色虚线外框 | 轮廓未知 | 虚线是画上去的，量不到可靠尺寸，不参与轮廓筛选 |

两种未知可以叠加（既灰又虚线）。没有信息的维度就不进入该格的候选约束。

### 6.3 类型图标

`tbCategory.IconFile` → `assets\types\<类型名>.png`。游戏格子里是白色剪影，程序按形状而非颜色识别（早期 Python 用 `cv2.matchShapes`，C# 侧对应 `TypeRecognizer`）。类型一旦参与筛选，估值候选会进一步缩小；识别出错时 `Valuation.FilterCandidates` 会逐级放宽，详见 §17.9。

### 6.4 游戏改版

调色改 `tbQuality.ColorHex / HueDeg / InGameHue`；换类型图标替换 `assets\types\` 对应 PNG。若改的是品质档位数量或格子布局，则要同步改代码里的品质顺序、类型列表和箱规格。

---

## 7. 盲盒箱规格

- 三种场次（大众 `common` / 新贵 `newrich` / 富豪 `rich`）箱子都是 **12 列 × 10 行 = 120 格**（`tbSettings`）。
- **不是每局都填满**：`BoxMinCells=96`，实际也出现过更少的“穷盲盒”；程序设置里有 `MinCells`/`MaxCells`（默认 96/120），局内可以按判断再手填总格数。
- 结算界面的「盲盒价值」= 箱内藏品价值之和，与成交价独立；盈亏 = 盲盒价值 − 获拍者花费。

估值因此是组合问题：已知部分格子 → 候选藏品集合收缩 → 估整箱，而不是固定件数地逐件相加。

---

## 8. 概率：现行存法与用法（取代旧 §8）

> **旧版 §8.1–§8.4 已经失效。** 它写的是“不存条件下概率，只存先验爆率 `DropRate`，由程序归一化”。那条路线在 v1.2.6–v1.2.9 已被替换：现在每种场次的 **7 种已知信息组合** 的概率都直接存进表里，程序不再读取或写回 `DropRate`。旧文保留在 git 历史里，这里重写为现行事实。

### 8.1 七种条件，每件藏品一行、七列

一条线索来自三个维度：**轮廓**（宽×高）、**品质**（C/B/A/S/Z）、**类型**（6 类）。至少知道其中一种，共有 `2³−1 = 7` 种非空组合，正好对应 `Probability1/2/3` 的七个列：

| 列 | 已知哪些信息 | 类 = 同一组条件的藏品 |
|---|---|---|
| `KnownOutline` | 轮廓 | 同 `(宽, 高)` |
| `KnownQuality` | 品质 | 同品质 |
| `KnownType` | 类型 | 同类型 |
| `KnownOutlineQuality` | 轮廓 + 品质 | 同 `(宽, 高, 品质)` |
| `KnownOutlineType` | 轮廓 + 类型 | 同 `(宽, 高, 类型)` |
| `KnownQualityType` | 品质 + 类型 | 同 `(品质, 类型)` |
| `KnownAll` | 轮廓 + 品质 + 类型 | 同 `(宽, 高, 品质, 类型)` |

- `Probability1` = 大众场 `common`，`Probability2` = 新贵场 `newrich`，`Probability3` = 富豪场 `rich`。三张表各 355 行，外键与展示列为 `AuctionId / CollectionID / ItemName`，其余就是上表七列（均为 DOUBLE）。
- **归一化粒度是“类”不是整列**：同类藏品的某一列条件概率之和为 1；整列之和等于类数（实测约 `9 / 5 / 6 / 37 / 40 / 27 / 110`）。
- **“什么都不知道”不存**：没有条件就没有条件分布，估值时退回价值权重本身；程序里对应 `ConditionTable.IndexFor → -1`、`Ratios → null`。
- 初始先验、场次差异、学习和重置的细节在 §20、§21；本节只讲现行概念与读取口径。

### 8.2 程序怎么用这七列估值

1. **先筛候选**：`Valuation.FilterCandidates` 用已知品质/类型/尺寸过滤；若三重条件导致空集，按尺寸→类型→都放宽回退，避免识别错一条线索估值归零。
2. **单格权重**：`Database.LoadItems` 不再提供 `DropRate`（对象里恒为 0），所以走价值权重分支 `ValueWeights(c) = 1/(c.ItemValue+1)^0.75`（归一化）。
3. **条件概率修正**：`ConditionTable.Ratios(candidates, mode, condition)` 取该类对应列的存储值，均值归一到 1 得到相对修正；与 `ValueWeights` 相乘后再归一。表在该类仍是均分时 `Ratios=null`，结果和纯价值权重一样（不会凭“均分”假装修正）；表被学习或按场次先验灌过后才开始改变分布。
4. **单格期望**：`Estimate.Expected = Σ p_i × ItemValue_i`；候选唯一或图案已认出具体件时直接取该件数据库基准价。**v1.3.1 起单格不再乘场次系数**，所以恒有 `期望 ≤ 候选最高价`。
5. **整箱层**：在 `AuctionPage.UpdateExpected` 里把已识别件的基准价与未识别部分按覆盖率、场次因子融合，并叠加玩家手填/蒙特卡洛/表格推断，见 §19、§22、§23。场次校准只乘在整箱层未识别部分。

一句话：**七列条件概率存的是类内相对可能性；估值时先验价值权重、条件表相对比例和已知具体件逐层配合。**

### 8.3 初始先验、学习与重置

- **初始值**：`tools/seed_quality_prior.py` 生成 `Probability1/2/3` 的初始分布并同步保存到 `ProbabilityInitial1/2/3`。含品质的 4 列类内同品质，保持均分；不含品质的 3 列（轮廓、类型、轮廓+类型）按场次×类内品质构成分配，样本不足时用全局场次品质分布平滑回退（§21）。
- **学习**：结算后 `AuctionPage.LearnConditionTable` 与历史导入 `ImportPipeline.Run` 收集可信的 `(mode, AuctionId, condition)` 命中，交给 `ConditionTable.Apply`。它先按类归一，再把当前类分布与其他场次同类件迁移混合（`MigrationWeight=0.7`），做自适应先验权重 `W=clamp(0.5×类池大小, 6, 24)` 的 Dirichlet 更新：`p = (p0×W + 命中次数) / (W + 观测数)`，最后类内归一写回（§20.6）。
- **实际库状态**：仓库内 `ZZZGG.accdb` 的 `Probability1/2/3` 在部分列已经偏离 `ProbabilityInitial1/2/3`（学习后的正常现象）；`ProbabilityInitial*` 保持初始快照，不随学习变化。
- **重置**：设置页「将概率重置为初始值」会把 JSON 质量先验 `data\probability.json` 重置，同时用 `ConditionTable.ResetToInitial` 把 `ProbabilityInitial1/2/3` 写回 `Probability1/2/3` 并刷新内存（需要 64 位 ACE 驱动；缺驱动时界面会明确提示数据库部分未还原，§24）。

### 8.4 旧字段 / 旧脚本的处置

- `tbCollection.DropRate`：已删除；老文档、老代码里的“爆率留空/回写 DropRate”都不再适用。估值里 `Item.DropRate` 只是兼容字段，`Database.LoadItems` 固定赋 0。
- `tbSettings.DropRateUnit`：仍留在配置表里但只是历史残留，现行概率不读它。
- `tools\create_db.ps1`、`tools\read_db.py` 是按早期 Schema 3.0 写的，仍提到 `DropRate`、`qryCollection`、没有建 `tbBlindBox`/`Probability*`；**不要拿它们检查或重建现行库**。现行初始先验用 `tools\seed_quality_prior.py`，盲盒参数用 `tools\make_blindbox_table.py` / `update_blindbox.py`。
- `legacy\python\` 是旧版原型，仍按旧的 DropRate/均匀逻辑，不代表交付行为。

---

## 9. 用 Access 手工维护（可选）

交付程序只依赖 Access Runtime。想手工修正藏品时可以用 Access 打开 `ZZZGG.accdb`（无宏代码；早期笔记里的 VBA 预览窗体不在仓库里，也不是必需）：

1. 改数据前先关掉正在跑的 ZZZGG 并备份 accdb，避免锁冲突。
2. `tbCollection` 中 `ImageFile` 只写文件名，实际图片放 `assets\images\`。
3. 批量粘贴时不要覆盖 `CollectionID`、`AuctionId`、`UpdatedAt` 等系统列；概率表不通过手工粘贴维护。

---

## 10. 批量录入

1. Excel 排好列：`名称 | 款式 | 图片文件 | 价值 | 宽 | 高 | 品质 | 类型 | 备注`（现行没有 `爆率` 列）。
2. 复制数据区到 `tbCollection` 第一个空行，跳过自动编号与更新时间；同名不同款必须填「款式」。
3. 355 件已由图鉴导入器维护，正常只需要更新图鉴后重跑 `tools\import_auction.py`，不需要手工录。

---

## 11. 日常维护

| 事项 | 做法 |
|---|---|
| 图鉴更新 | 重跑 `python tools\import_auction.py`（幂等，按 AuctionId 覆盖） |
| 备份 | 关闭 Access/ZZZGG，复制 `ZZZGG.accdb`；脚本备份统一命名 `ZZZGG_backup_YYYYMMDD_HHmmss.accdb`，不改扩展名 |
| 条件概率初始化/重置初始快照 | `python tools\seed_quality_prior.py` 写先验并同步 `ProbabilityInitial1/2/3`；玩家学习后可在设置页「将概率重置为初始值」从 Initial 还原 |
| 整箱模型重拟合 | `python tools\blindbox_refit.py` 计算、`python tools\update_blindbox.py` 写回 `tbBlindBox`；详见 §19.7 |
| 文件变大变慢 | Access 里「压缩和修复数据库」或脚本前先备份 |
| 库文件位置 | 不要长期放在 OneDrive 等实时同步目录（`.laccdb` 锁文件可能与同步冲突）；当前项目已放在非同步的本地目录 |
| 重建空库 | **不要用 `tools\create_db.ps1 -Force` 动现行库**：它只反映早期 Schema 3.0，不含后来新增的 `tbBlindBox` 与 `Probability*`，且带已废弃的 `DropRate`/`qryCollection`。当前稳妥做法是备份后从仓库的 `ZZZGG.accdb` 恢复，再按需重跑导入/先验脚本 |

---

## 12. 程序怎么读写 Access（现行 C#）

- 交付程序用 `System.Data.OleDb` + ACE OLEDB 提供程序 `Microsoft.ACE.OLEDB.12.0`（`Core\Database.cs`），必须 64 位。所有连接经 `Database.OpenRead / OpenWrite`，失败归为 `FileMissing / DriverMissing / LoadFailed` 并抛 `DatabaseUnavailableException`。缺驱动时首页横幅、图鉴/局内整页提示、导入弹窗、设置重置都会给出说明（§24）。
- **读取**：`Database.LoadItems` 读 `tbCollection`（按品质、价值排序），末尾 `ConditionTable.Attach` 读 `Probability1/2/3` 并按类归一后挂到每件藏品的 `ConditionProbabilities`；`LoadQualityHues` 读 `tbQuality.InGameHue`；`LoadBlindBoxModels` 读 `tbBlindBox`（读不到则退回内置兜底）。
- **写入**：只在学习/重置时写 `Probability1/2/3`（`ConditionTable.Apply`、`ResetToInitial`，带事务）。`tbBlindBox` 不写，由拟合脚本更新。程序不写 `tbCollection`。
- Python 工具用 ODBC `Driver={Microsoft Access Driver (*.mdb, *.accdb)}` + `pyodbc`，同样要求 64 位 Python/驱动。调试可用环境变量 `DUKE_DB` 指定库、`DUKE_ACE_PROVIDER` 模拟缺驱动（§17.6、§24）。

---

## 13. 常见坑

- **名称重复**：唯一索引是 `(ItemName, VariantLabel)`，同名不同款必须填款式；同一 ID 不要重复导入。
- **图片不显示**：`ImageFile` 不能带路径；图片必须在 `assets\images\`。
- **`.laccdb`**：Access 打开时的正常锁文件，关闭后消失；写库失败先检查是否有别的程序独占。
- **轮廓不是矩形**：当前只支持 `宽×高` 矩形；宽高来自图鉴的 `size` 列要交换成宽×高。
- **像 `3x2` 还是 `3×2`**：图鉴源数据用 U+00D7 乘号，程序内部用整数宽高，不靠字符串比较。
- **缺驱动**：报“provider is not registered on the local machine”时请装 64 位 Microsoft Access Runtime；从微软官网下载到 `OfficeSetup.exe` 是正常的 AccessRuntimeRetail 引导器，不是误下整套 Office，详见 README「缺少 Access 驱动怎么办」。
- **别信旧文档里的爆率**：`DropRate` 已不在当前表里；要验证概率请查 `Probability1/2/3` 与 `ProbabilityInitial1/2/3`（§8、§20）。

---

## 14. 早期 Python 原型（`legacy\python\`，仅历史参考）

> 本节对应最初的算法实验台，**不参与发布，也未跟进现行估值/概率模型**。它用 `DropRate` 先验或均匀分布逐块求和，没有 `tbBlindBox`、`ValueModel`、七列条件概率、`MaskedMatcher` 这些后来的机制。保留命令与源码只为看懂演进来历。

早期流程：`main.py` 对单张截图识别并输出表，`live.py` 抓屏悬浮窗，`app\vision\` 做网格/分块/品质/虚线检测，`app\valuation.py` 按候选归一化估值，`app\db.py` 用 pyodbc 读库。当时的结论（如“爆率未录入时均匀分布”）只描述那个版本，现行行为以 §8、§17–§24 为准。

---

## 15. 当前局限与后续方向

1. **整箱件数不固定**：现在按已识别件 + 未识别区域的统计模型估算，没有硬性的“每箱固定件数”约束。
2. **近色/小图案识别**：`MaskedMatcher` 已大幅降低空名块，但 1×1 武备/布摆件的近色变体仍是难点（§16.3.1、§22.5）。
3. **“上限”不是建议出价**：上限是箱值的 P90 分位，按它出价可能亏损；后续可考虑把上限拆成可信度折扣或明确标注（§22.5）。
4. **Access 运行时依赖**：尚未迁移 SQLite；目前以 README 安装说明 + 缺驱动友好提示/重试处理（§24）。
5. **图鉴/手填数据与模型融合**：权重、覆盖率、蒙特卡洛与手填融合详见 §19.8–§19.10；模型仍依赖历史样本质量。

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
- 若想去掉对系统已装 Windows App Runtime 的依赖，可把 `ZZZGG.csproj` 里 `WindowsAppSDKSelfContained` 改 `true` 再发布，体积会更大；这不会去掉 .NET 与 64 位 Access Runtime 的依赖。

### 16.2 怎么用

1. 双击 `ZZZGG.exe`。窗口置顶默认关闭，需要的话在设置页打开「窗口置顶」。
2. 打开游戏「赌神」，进入拍卖界面（**窗口模式或无边框窗口**，独占全屏抓不到）。
3. 窗口里自动出现：整箱期望、保守估值、建议上限、每块明细。
4. 画面不变不重绘；线索揭示后数值自动更新。

### 16.3 核心模块（早期与 Python 对照，现已分叉演进）

| 文件 | 早期对应 | 作用 |
|---|---|---|
| `Core\BoardLocator.cs` | `app\vision\board.py` | 定位 12×10 网格（相位一致性拟合格距，不依赖分辨率） |
| `Core\TileAnalyzer.cs`、`Core\TypeRecognizer.cs` | `app\vision\tiles.py` | 逐块识别：色相→品质、灰块→品质未知、虚线框→轮廓未知、剪影→类型 |
| `Core\Valuation.cs` | `app\valuation.py` | 候选筛选 + 价值权重 + 七列条件概率修正 + 单格期望；现在不含场次系数 |
| `Core\ConditionTable.cs` | —（C# 新增） | 读/写 `Probability1/2/3`：按类归一、Dirichlet 学习、从 `ProbabilityInitial*` 重置 |
| `Core\Database.cs` | `app\db.py` | Access 连接入口、读藏品/色相/盲盒模型、错误分类；**程序仍会写条件概率表** |
| `Core\BlindBoxModel.cs`、`Core\ValueModel.cs` | —（C# 新增） | `tbBlindBox` 参数与整箱分位；品质有效单价模型与场次因子（§19、§22） |
| `Core\ScreenCapture.cs`、`Core\GameCapture.cs` | `app\live.py` 的抓屏 | 抓取游戏窗口/主屏画面 |
| `Core\Scanner.cs`、`Core\MaskedMatcher.cs`、`Core\ValuationReader.cs` | `app\live.py` 的 `read_board` | 串起识别与界面判定、结算页掩码匹配、参考估值/结算数字 OCR |

早期回归（本地 `tests\cstest`，不入库）曾用 `tests\shot_auction.png` 对齐 Python 的 21 块结果；现在的识别、条件概率和整箱模型已经超出那版原型，回归以 `tools\RecogEval` 和 §24 的界面实测为准。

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

一键发布/打包（推荐）：

```powershell
.\build\publish.ps1                      # 发布单文件到 src\publish\
.\build\release.ps1 -Version 1.3.3       # 生成 build\release\ZZZGG-1.3.3.zip
```

手工编译/发布必须用 **Visual Studio 自带的 MSBuild**（.NET SDK 的 MSBuild 缺 PRI 任务，`dotnet build` 可能报 MSB4062）。示例路径按本机 VS 18 Community，其它版本改对应路径：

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

设了 `DUKE_IMAGE` 就不抓屏，改成反复识别这张图——用来验证界面渲染、调参数，不用真开游戏。完整调试开关表见 §17.6。

### 16.6 早期待办的去向

- 「按爆率加权」：旧的 `DropRate` 方案已废弃；现行是按场次存七种条件概率并学习，见 §8、§20、§21。
- 「类型识别」：已实现（`TypeRecognizer` 轮廓形状匹配），见 §17.9。
- 本局投入、剩余出价次数、提前竞拍提示等玩法信息：仍不在程序范围内。

## 17. 界面版：主界面 / 图鉴 / 局内 / 设置

### 17.1 四个页面

| 页面 | 打开方式 | 内容 |
| --- | --- | --- |
| 主界面 | 启动默认 | 标题、上一局盈亏 / 藏品价值 / 估值盈亏比例、三张场次卡（入场费 / 推荐本金 / 匹配）、底部图鉴、导入、当前场次；数据库异常时顶部显示提示横幅 |
| 图鉴 | 主界面底部「图鉴」 | 左：轮廓 / 稀有度 / 类型三级多选筛选；右：藏品卡片（图标、类型、轮廓、品质、价值）+ 底部筛选结果的平均价值与件数；数据库异常时整页安装/排查提示 |
| 局内 | 点任意场次卡的「匹配」 | 左：整箱期望 + 保守 / 上限 + 参考估值 + 识别明细；右：稀有度与类型的统计表、手填输入与导出；缺驱动时整页提示 |
| 设置 | 右上角「!」 | 语言、窗口置顶、强调色 / 背景色、重置概率、重置盈亏比例计数、学习进度、画面捕获状态、备注 / 作者 / 声明、版本号 |

四个页面共用同一个窗口常量 `MainWindow.WindowWidth/Height = 1010×790`（可拖动缩放、不可最大化）。「窗口置顶」默认关闭，可在设置页开启。返回键在左上角；离开局内页或局内关窗会确认。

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

三个区：`ui`（界面文案，含数据库异常提示与按钮）、`settings`（设置页）、`text`（备注 / 作者 / 声明）。加新语言只要再放一个 `xx-XX.json`，并把语言代码加进 `Services\I18n.cs` 的 `Available` 与 `Names`。

> 早期版本用的是 `.ini`，但 OneDrive 同步会排除 ini 文件（用户为了挡 `desktop.ini`），语言包传不过去，所以统一改成了 JSON。

缺键时回退到简体中文，再缺就显示键名本身 —— 方便发现漏翻。整个语言文件解析失败时也只是退化成显示键名，不会崩。

### 17.3 颜色怎么改

设置页的颜色**没有取色盘**，只有两个色板做预览，实际靠手动输入：

- **HEX**：接受 `#RRGGBB`、`#RGB`、不带 `#` 的 6 位写法，回车即生效
- **RGB**：三个 0~255 输入框，任一框改完就同步回 HEX

两个方向都会实时刷新色板并写进 `settings.json`，背景色改完连标题栏一起变。输入的 HEX 不合法（长度不对、含非十六进制字符）时直接忽略，不会打断已有配色。

### 17.4 数据文件（运行时生成在 `data\`）

| 文件 | 内容 |
| --- | --- |
| `settings.json` | 语言、强调色、背景色、是否置顶（默认否）、全局最少/最多格数（默认 96/120） |
| `stats.json` | 当前场次；上一局盈亏/箱值/三档估值/场次；按三档估值出价的胜率计数；`Rounds` 逐局各品质件数与实际价值观测（最多 500 条，供 `ValueModel` 反解有效单价） |
| `probability.json` | 三场次 × 五品质的期望件数、Samples、平均占格 Cells（早期先验 + 结算学习），设置页「学习进度」读它；也供 `ProbabilityStore.EstimateTotal` 等旧调用 |
| `calibration.json` | `ValueModel` 的场次因子（`version: 2`，当前默认 common 0.883 / newrich 1.427 / rich 1.222）；旧版本文件会被忽略；`ImportPipeline` 在无 `tbBlindBox` 时才可能写它 |
| `history\`、`exports\` | 对局归档与手动导出（本地数据，按需生成） |

这些都是本机运行数据，程序自己读写，玩家不用管；发布包不附带。**真正影响单格条件分布的七列概率在 `ZZZGG.accdb` 的 `Probability1/2/3`，不是 `probability.json`。**

`probability.json` 的初始值按各场次品质权重 × 21 件生成：大众场 C 2.18 / B 3.68 / A 6.89 / S 8.25 / Z 0（大众不出 Z 是硬规则，学习后也会压回 0）；新贵场接近全库分布（C 1.89 / B 3.19 / A 5.99 / S 7.16 / Z 2.77）；富豪场向高档倾斜但 C 仍可能出（C 0.63 / B 2.94 / A 6.09 / S 7.98 / Z 3.36）。结算学习按指数滑动平均 `count = count*(1-w) + 观测*w`，`w = max(0.15, 1/(Samples+2))`。设置页的「重置概率」会重置它**并**把数据库条件概率表还原到 `ProbabilityInitial1/2/3`（§8.3、§20.6）。

### 17.5 发布

```powershell
.\build\publish.ps1
```

一条命令：关掉旧进程 → 发布单文件 → 把 `languages` 拷到 exe 旁边。产物 `src\publish\ZZZGG.exe`（约 124 MB，体积主要是 `opencv_world4100.dll`）。打包分发版用 `.\build\release.ps1 -Version 1.3.3`，生成 `build\release\ZZZGG-1.3.3.zip`（含 exe、languages、assets、accdb、README、LICENSE）。

> 注意：单文件打包会把 `publish` 目录里已有的 exe 一起吃进去，所以脚本每次先清空 `publish`。

### 17.6 调试开关

| 环境变量 | 作用 |
| --- | --- |
| `DUKE_IMAGE` | 不抓屏，改读这张图，反复识别（调界面/参数用） |
| `DUKE_START` | 启动页：`main` / `catalog` / `auction` / `settings` |
| `DUKE_DB` | 显式指定数据库路径 |
| `DUKE_ROOT` | 强制指定程序根目录（找 accdb、assets、languages） |
| `DUKE_ACE_PROVIDER` | 仅调试：覆盖 OLEDB 提供程序名；填不存在的名字（如 `Microsoft.ACE.OLEDB.99.0`）模拟缺 Access 驱动 |
| `DUKE_PROCESS` | 抓屏目标进程名，默认 `ZenlessZoneZero` |
| `DUKE_TABLE_HINT` | 调试统计表预置，如 `C:74:27,B:32:11`（品质:占格:件数） |

`DUKE_IMAGE` 对主界面的自动跳转也生效：指到结算图启动，程序会自己从主界面跳进局内页、学完这一局。

### 17.7 结算学习与自动跳转

三个页面能自己串起来，不用手点：

1. **主界面盯屏**：加载藏品/色相成功后启动后台轮询（约每 60 ms 一帧，识别后更稀疏）；识别到局内板面自动切到局内页，场次选择界面的选中描边需连续两帧一致才采纳并写入 `stats.json`。读库失败时不启动轮询，而是显示数据库提示（§24）。
2. **局内页识别**：先按局内布局（板面在左半边）试，失败再按结算布局（板面在右半边）试。两种布局用 ROI（感兴趣区域）区分：局内 `x 12%~44%`，结算 `x 38%~90%`。
3. **结算学习**：识别到结算板面后，统计本局各品质件数与总占格，写进 `probability.json`（`w = max(0.15, 1/(样本数+2))` 的指数滑动平均）；同时把可信的藏品命中交给 `ConditionTable.Apply` 在后台更新数据库的 `Probability1/2/3`；记录 `Rounds` 供品质有效单价模型学习。状态栏提示「已从结算界面学习 N 件藏品」。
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

### 17.12 当前局限与后续

早期列出的「场次自动识别」「类型识别」「整箱未揭示区域估计」都已经落地（§17.9、§17.11、§19、§22、§23）。仍然存在的局限见 §15、§22.5：近色/小图案识别、上限≠建议出价、没有固定件数硬约束、仍依赖 64 位 Access Runtime。稀有度在表格里用色块 + 字母展示，不是刚需。

## 18. 模型假设与已知近似

- 一个盲盒装多少件没有作为硬约束输入；模型用已识别件的基准价 + 未识别区域的条件期望/整箱因子估计，玩家可在右侧手填总格数/总价值/单价修正。
- 线索按 **轮廓 / 品质 / 类型** 三个维度、七种非空组合建模（§8、§20）；未识别的维度不进入当前格的条件约束。
- 单格能认出具体藏品时直接取基准价；否则取候选池概率加权平均。各格求和只是近似，同箱内实际并非严格独立。
- 场次校准只乘整箱未识别部分（§23）；玩家手填与模型/蒙特卡洛按 §19.8–§19.10 融合。

## 19. 盲盒估值模型（v1.2.2）

> **历史章节**：记录模型从 v1.2.2 起的演进。19.2 的参数表是当时的取值，19.3 中「已知件 × K」的做法已被 v1.3.0（§22）与 v1.3.1（§23）取代：现在认出具体件直接取数据库基准价，场次因子只乘整箱未识别部分。19.7 的重拟合结果已写回数据库。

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

> 上表及内置兜底是 v1.2.2 的参数；仓库 `ZZZGG.accdb` 的 `tbBlindBox` 已在 v1.2.4 重拟合为 `common K=1.07 σ=0.05`、`newrich K=1.11 σ=0.13`、`rich K=1.13 σ=0.16`（`MedianBox`/`SampleCount` 见 19.7）。以表里实际值为准。

### 19.3 代码怎么用

- `AuctionPage.KnownValue(item)`（v1.2.2 当时）：认出 `ItemId` 的格子，价值 = 数据库基准价 × K。**现行 v1.3.1 已去掉 ×K，见 §23。**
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

## 20. 藏品条件概率表（Probability1/2/3、ProbabilityInitial1/2/3、ProbabilityOriginal1/2）

> **现行实现细节**。三张主表 `Probability1/2/3` 与初始快照 `ProbabilityInitial1/2/3` 是程序实际读写的对象；`ProbabilityOriginal1/2` 只是早期两种先验的实验对比表，程序不读。表格总览见 §3，概念与公式见 §8。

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

### 20.2 早期试验的两种备选先验（现仅存于 ProbabilityOriginal1/2）

- `ProbabilityOriginal1`：类内均分 `1/N`（旧先验）。
- `ProbabilityOriginal2`：反价值先验，先归一化再向均分收缩
  `p_i = (1-α)/N + α · (S - v_i) / (S·(N-1))`，`α = 0.25`。

注意原始公式 `(S - v_i)/S` 在 `N > 2` 时类和为 `N-1`，不是合法概率分布；归一化后的分母是 `S·(N-1)`。

这两张表各 1065 行（3 个 `Mode` × 355 件），仅用于 §20.3 的留出评估；**现行程序使用的是 §21 的场次品质先验**，其初始快照存在 `ProbabilityInitial1/2/3`。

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

当前数据库状态：`ProbabilityInitial1/2/3` 保存 `seed_quality_prior.py` 灌入的场次品质先验快照；`Probability1/2/3` 是现行表，读取即生效，且部分列已经带有后续学习造成的偏移（2026-12-20 核对：三场次的 `KnownOutline / KnownQuality / KnownType / KnownOutlineType / KnownQualityType` 与初始几乎一致，`KnownOutlineQuality` 与 `KnownAll` 最大绝对偏差约 0.17–0.30）。这是正常的学习结果，不是数据损坏；若要回到初始值请用设置页重置或 `ResetToInitial`。若想尝试其它初始先验，应先备份，再用 `tools/` 脚本重新生成 `ProbabilityInitial*` 并重置到主表。

备份约定：数据库备份一律命名为 `ZZZGG_backup_YYYYMMDD_HHmmss.accdb`（保留 `.accdb` 扩展名，不要写成 `xxx.accdb.bak`）。

### 20.5 工具

- `tools/build_original_probability.py`：备份 accdb + 重建实验表 `ProbabilityOriginal1/2`（带 `Mode` 列，每表 1065 行；程序不读）。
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
- 不含品质的列（`KnownOutline`、`KnownType`、`KnownOutlineType`）：类内优先按该场次、该类的品质构成 `P(品质|场次, 类)` 分配，样本不足时用全局 `P(品质|场次)` 做 Laplace 平滑回退（`SMOOTH=10`），同品质内再均分；
- 每列按类归一到 1（`seed_quality_prior.py` 写完会校验，异常数为 0）。

写完后程序读取即生效：`ConditionTable.Ratios` 返回的类内相对比例不再等于 1，`Valuation.EstimateFor` 会把它乘到价值权重上。刚 seed 时的典型例子（`ProbabilityInitial1/3` 中「2×1 战术装备」的 `KnownOutline` 列）：`微创药剂(C)` 在 common 是 0.04794、rich 是 0.01474；`传奇武备·命破-Lv.60(Z)` 在 common 是 0.000123、rich 是 0.003465——正好是「入门场 C 常见、富豪场 Z 才有」。实际库经过学习后数值会有偏移，以表为准。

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

## 24. 缺少 Access 驱动时的降级与重试（v1.3.2）；文档与隐私整理（v1.3.3）

### 24.1 问题与根因（v1.3.2）

Issue #2 反馈：在缺少 Access 驱动的 Windows x64 环境，点「图鉴」闪退、首页不启动抓屏。根因是程序所有藏品与概率读写都依赖 `Microsoft.ACE.OLEDB.12.0`，而连接逻辑散落在 `Database` 与 `ConditionTable`，异常没有统一归类：首页 `MainPage.StartWatch` 把异常吞掉后 `return`（界面看似正常但不抓屏）、`CatalogPage.LoadCatalog` 未捕获异常直接冒到 UI 线程导致闪退、`AuctionPage.StartPolling` 的加载异常留在后台任务里无人处理。

实测：缺提供程序时 `OleDbConnection.Open()` 抛 `InvalidOperationException`（`The 'Microsoft.ACE.OLEDB.12.0' provider is not registered on the local machine.`）；只装了 32 位驱动、或没装 64 位 Access Runtime 时同样如此。系统已有包含 Access 的 64 位 Microsoft 365 时通常已注册 `ACE.OLEDB.12.0 / 16.0`，无需再装 Runtime。官方 Access Runtime 现在是 Office 即点即用的共享引导器：下载到的 `OfficeSetup.exe` 带 `ProductreleaseID=AccessRuntimeRetail`，只安装 Access Runtime（含 ACE/OLEDB），不是整套 Office。安装说明、为什么文件名叫 OfficeSetup.exe、以及 64 位要求都写在 README 的「缺少 Access 驱动怎么办」。

### 24.2 实现

- `Core\Database.cs`：新增 `Provider` / `ProviderName`、`OpenRead(path)` / `OpenWrite(path)`，所有连接统一经它们；`Core\DatabaseError.cs` 定义 `DatabaseErrorKind { FileMissing, DriverMissing, LoadFailed }` 与 `DatabaseUnavailableException`。缺库文件、提供程序未注册、其它读取异常分别归类；`ConditionTable` 的读写也改用统一入口。
- `Services\DatabaseNotice.cs`：把异常翻译成当前语言的标题/正文，四种语言（zh-CN / zh-TW / en-US / ja-JP）的文案在各自语言包 `ui.db_*`；官方下载地址集中在 `RuntimeDownloadUrl`。只有 `DriverMissing` 才显示「打开下载页面」。
- **首页**：顶部 `DbBanner` 显示原因、解决办法、「重试」「打开下载页面」。加载失败时清空池/色相且不启动轮询，不再静默；重试成功会收起横幅并重新开始监视，同时 `BlindBoxModels.Reload()` 清掉此前缓存的兜底模型。
- **图鉴**：`LoadCatalog` 捕获异常后隐藏内容网格，显示整页提示（原因 + 重试 + 打开下载页 + 返回首页）。恢复后点重试会重新加载并显示藏品，无需重启。顶栏返回始终可用。
- **局内**：把读库从识别循环中分离并捕获；失败时隐藏主体/状态栏，显示整页提示，提供重试、下载、返回首页。重试成功回到正常轮询。抓屏/识别循环之外的意外错误另写 `data\last_error.txt` 并显示在状态栏，不再被误报为读库错误。
- **导入 / 设置**：缺库或读库异常时以同一套 `DatabaseNotice` 弹窗说明；设置页重置概率时若数据库部分失败，会明确告知「概率文件已重置，但数据库概率表未还原因」，不会只显示成功。
- 设置页版本号改为读取程序集版本（旧代码硬编码 `1.1.1`，与实际版本脱节）。

### 24.3 验证

- 正常环境（本机 64 位 Microsoft 365，`ACE.OLEDB.12.0/16.0` 均注册）：发布版首页无横幅，图鉴 355 件，局内显示「已加载 355 件藏品」。
- 模拟缺驱动（调试时临时指向不存在的提供程序；正式代码也可用 `DUKE_ACE_PROVIDER=Microsoft.ACE.OLEDB.99.0`）：首页横幅出现且重试不崩溃；点图鉴与进局内都显示整页提示、不闪退；「返回首页」正常；设置页重置概率弹出缺驱动说明；重试一直保持提示不崩溃。
- 缺库文件（把发布版 exe + languages 复制到没有 `ZZZGG.accdb` 的临时目录）：首页横幅与图鉴整页都显示「找不到数据库文件」且不显示下载驱动按钮；把 accdb 放回同目录后在图鉴点「重试」，立即恢复 355 件。
- 四语言语言包键数一致（各 141 键），`dotnet/MSBuild` Debug 与 Release 发布 0 错误（仅保留既有 CS8629 可空警告）。

### 24.4 v1.3.3 文档、README 称谓与隐私清理

- 本文档按 v1.3.2/v1.3.3 实现重整：§1–§18 重写为现行结构与行为，删除「不存条件概率 / DropRate 留空」等失效说法（见 §8），修正 `tbCollection` 已无 `DropRate`、当前库对象/窗口尺寸/数据文件/调试开关等事实；§19–§23 保留为带标注的设计记录；新增本节。
- README 中对自己的称呼由「作者」改为 **沧海**；程序内设置页的作者栏、四种语言包与 `LICENSE` 保持原样。
- 删除 `tools\viz_compare.py`、`tools\viz_fg.py` 里写死的本机盘符路径，改为按脚本所在位置推导项目根目录，和其余工具一致。提交信息不再写本机绝对路径或用户名目录。
