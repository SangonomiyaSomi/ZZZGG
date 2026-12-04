# ZZZGG · 绝区零「赌神」盲盒估价器

[简体中文](README.md) · [English](README.en.md) · [日本語](README.ja.md)

> 看懂一个你不知道内容的盲盒大概值多少钱。

绝区零「拍卖大亨」玩法里，每局四个人竞拍一个内容未知的盲盒：12×10 的格子箱，里面摆着若干藏品，只能靠线索一点点揭示轮廓、品质、类型。**这东西该出多少钱**——这个程序帮你算。

它盯着你的屏幕，认出板面上已经露出来的东西，推断还没露出来的可能是什么，最后给出一个期望值。打完一局它还会把结果记下来，慢慢把每个场次的概率校准到接近真实。

## 它做什么

- **局内实时看板**：自动识别板面上的每一件藏品（品质、轮廓、类型），算出整箱期望、保守值和建议出价上限
- **参考估值对照**：OCR 读游戏自己给的那个区间，跟程序算的放在一起看
- **手动补信息**：右侧统计表里「总价值」可以自己填，双击就能改，本局内不会被覆盖
- **结算学习**：打完一局自动读结算界面，记录各品质件数与总占格，修正概率，弹窗显示盈亏
- **图鉴**：355 件藏品，按轮廓 / 稀有度 / 类型多选筛选，底部显示筛选结果的平均价值
- **多语言**：简体中文、繁體中文、English、日本語，语言包是外挂 JSON，可以自己加

## 快速开始

1. 解压或 clone 到本地
2. 直接运行 `src/publish/ZZZGG.exe`（单文件，不需要装 .NET）
   - 前提：Windows 10/11 x64，装了 **.NET 9 桌面运行时** 和 **Windows App Runtime 1.7**
3. 程序会自动在上级目录找到 `ZZZGG.accdb`；找不到可以用环境变量 `DUKE_DB` 指定
4. 进游戏，切到「窗口」或「无边框窗口」模式（独占全屏抓不到），程序会自己跟着界面走

## 目录结构

```
ZZZGG/
├─ ZZZGG.accdb          数据库：355 件藏品 + 品质/类型字典 + 配置
├─ assets/
│  ├─ images/           355 张藏品图（文件名对应数据库 ImageFile 列）
│  └─ types/            6 个类型图标（文件名就是类型名）
├─ src/                 C# WinUI3 程序
│  ├─ Core/             识别与估值引擎（网格定位、逐格识别、类型识别、OCR、概率）
│  ├─ Pages/            主界面 / 局内 / 图鉴 / 设置
│  ├─ Services/         配置、主题、多语言、概率存储
│  ├─ languages/        语言包（外挂 JSON，发布时跟 exe 放一起）
│  └─ publish/          发布产物
├─ tools/               建库与导入脚本（Python / PowerShell）
├─ build/publish.ps1    一键发布脚本
├─ docs/DEVELOPMENT.md  开发笔记：识别算法怎么调的、每个坑是怎么踩的
└─ data/               运行时生成（settings / stats / probability），已 gitignore
```

## 数据从哪来

藏品数据来自 [dukezzz 图鉴站](https://github.com/) 开源仓库的 `auction-catalog.json`，由 `tools/import_auction.py` 导入，图片一并转成 PNG 存到 `assets/images/`。那个仓库体积很大（约 950 MB），没有放进本仓库，需要重跑导入时自己 clone 到项目根目录。

> **注意宽高是反的**：`auction-catalog.json` 里的 `size` 写的是「行×列」（如 `3×2` 指 3 行 2 列），而游戏界面和本项目用的是「宽×高」（`2×3` 指 2 列 3 行）。导入脚本已经做了交换。如果重新导入后轮廓全都不对，先检查这里——之前就是这个问题让结算识别率卡在 22/34。

## 从源码构建

```powershell
# 编译
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" `
  ZZZGG.csproj /t:Restore,Build /p:Configuration=Debug /p:Platform=x64

# 发布单文件版（自动把 languages 复制到 exe 旁边）
./build/publish.ps1
```

需要 .NET 9 SDK、Windows App SDK 1.7、Visual Studio（提供 AppxPackage 的 MSBuild 任务）。

## 调试开关

| 环境变量 | 作用 |
|---|---|
| `DUKE_IMAGE=<图片路径>` | 不用抓屏，拿一张图当屏幕回放 |
| `DUKE_START=main\|auction\|catalog\|settings` | 启动直接进某一页 |
| `DUKE_DB=<accdb 路径>` | 指定数据库 |

## 已知限制

- 独占全屏抓不到画面，必须用窗口化 / 无边框
- 参考估值靠 OCR，字体或分辨率大幅变化时可能读不到（读不到显示 `—`）
- 概率是「先验爆率」口径，默认均匀分布，需要靠实际游玩慢慢校准；这正是「结算学习」存在的意义

## 致谢

特别感谢 **@dotty77** 提供资源支持（[dukezzz-pages-test](https://github.com/dotty77/dukezzz-pages-test)）——355 件藏品的名字、图片、轮廓、品质、类型和价格，全部来自这个图鉴站的公开数据。

## 声明

测算所用的概率源于大量游玩的验证，本项目从未接触游戏源代码。

本项目仅用于学习和个人研究，与米哈游 / 绝区零官方无关。

关于「全自动」：**后续没有考虑把本项目进化成全自动竞价人工智能的打算**，当前版本也不包含任何角色技能、竞价信息类数据，或人工智能决策算法——它只做一件事：把你看得见的板面算成一个数。这块留白，期待有能力的人去探索。

## License

MIT
