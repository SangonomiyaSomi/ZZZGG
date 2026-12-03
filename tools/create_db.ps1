# -*- coding: utf-8 -*-
# 重建「绝区零赌神数据库」结构与字典数据（v3）
#
# 用法：
#   pwsh -File build\create_db.ps1            # 库已存在则拒绝
#   pwsh -File build\create_db.ps1 -Force     # 删库重建（数据清空！）
#
# 只建结构 + 字典 + 配置，不灌藏品。藏品由 tools\import_auction.py 导入。

[CmdletBinding()]
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$Root    = Split-Path -Parent $PSScriptRoot
$dbPath  = Join-Path $Root 'ZZZGG.accdb'
$imgDir  = Join-Path $Root 'assets\images'

Write-Host "目标库：$dbPath"
if (Test-Path -LiteralPath $dbPath) {
    if (-not $Force) { throw "数据库已存在：$dbPath`n如需重建请加 -Force（原有数据会丢失）" }
    Remove-Item -LiteralPath $dbPath -Force
}
Get-ChildItem -LiteralPath $Root -Filter '*.laccdb' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
if (-not (Test-Path -LiteralPath $imgDir)) { New-Item -ItemType Directory -Path $imgDir | Out-Null }

# ---------- 1. 创建空 .accdb ----------
Write-Host "创建数据库..."
$cat = New-Object -ComObject ADOX.Catalog
$cat.Create("Provider=Microsoft.ACE.OLEDB.12.0;Data Source=$dbPath")
$cat.ActiveConnection.Close()
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($cat)

# ---------- 2. 建表 / 索引 / 视图 ----------
$conn = New-Object -ComObject ADODB.Connection
$conn.Open("Provider=Microsoft.ACE.OLEDB.12.0;Data Source=$dbPath") | Out-Null
$conn.CommandTimeout = 30

function Invoke-Sql([string]$Sql) {
    Write-Verbose $Sql
    $conn.Execute($Sql) | Out-Null
}

$ddl = @(
    # 品质字典：C / B / A / S / Z，带色卡色相与局内实测色相
    "CREATE TABLE tbQuality (
        QualityCode VARCHAR(1) NOT NULL,
        SortOrder   SHORT NOT NULL,
        ColorHex    VARCHAR(7),
        HueDeg      DOUBLE,
        InGameHue   DOUBLE,
        ColorName   VARCHAR(10),
        CONSTRAINT PK_tbQuality PRIMARY KEY (QualityCode)
    )",

    # 类型字典：6 大类 + 图标文件名
    "CREATE TABLE tbCategory (
        CategoryName VARCHAR(20) NOT NULL,
        SortOrder    SHORT NOT NULL,
        IconFile     VARCHAR(255),
        CONSTRAINT PK_tbCategory PRIMARY KEY (CategoryName)
    )",

    # 藏品主表
    "CREATE TABLE tbCollection (
        CollectionID COUNTER NOT NULL,
        AuctionId    LONG,
        ItemName     VARCHAR(100) NOT NULL,
        VariantLabel VARCHAR(10),
        ImageFile    VARCHAR(255),
        ItemValue    CURRENCY,
        WidthCells   SHORT,
        HeightCells  SHORT,
        QualityCode  VARCHAR(1),
        CategoryName VARCHAR(20),
        DropRate     DOUBLE,
        ItemDesc     MEMO,
        IconSource   VARCHAR(255),
        IsAnimated   YESNO,
        Notes        MEMO,
        UpdatedAt    DATETIME,
        CONSTRAINT PK_tbCollection PRIMARY KEY (CollectionID),
        CONSTRAINT FK_tbCollection_Quality  FOREIGN KEY (QualityCode)  REFERENCES tbQuality (QualityCode),
        CONSTRAINT FK_tbCollection_Category FOREIGN KEY (CategoryName) REFERENCES tbCategory (CategoryName)
    )",

    # 程序读写的小配置表
    "CREATE TABLE tbSettings (
        SettingKey   VARCHAR(50) NOT NULL,
        SettingValue VARCHAR(255),
        Remark       VARCHAR(255),
        CONSTRAINT PK_tbSettings PRIMARY KEY (SettingKey)
    )",

    # 名称 + 款式 唯一（哲款/铃款同名，不能只按名称唯一）
    "CREATE UNIQUE INDEX idxNameVariant ON tbCollection (ItemName, VariantLabel)",
    "CREATE UNIQUE INDEX idxAuctionId   ON tbCollection (AuctionId)",
    "CREATE INDEX idxQuality  ON tbCollection (QualityCode)",
    "CREATE INDEX idxCategory ON tbCollection (CategoryName)",

    # 视图：把宽高拼成 3x2 形式
    "CREATE VIEW qryCollection AS
     SELECT CollectionID, AuctionId, ItemName, VariantLabel, ImageFile, ItemValue,
            WidthCells, HeightCells,
            WidthCells & 'x' & HeightCells AS OutlineSize,
            QualityCode, CategoryName, DropRate, IsAnimated, Notes, UpdatedAt
     FROM tbCollection"
)

foreach ($sql in $ddl) { Invoke-Sql $sql }
Write-Host "表/索引/视图创建完成"

# ---------- 3. 字典与配置 ----------
$quality = @(
    @{ Code = 'C'; Order = 1; Hex = '#379C71'; Hue = 154; InGame = 133; Name = '绿' },
    @{ Code = 'B'; Order = 2; Hex = '#3578CE'; Hue = 214; InGame = 211; Name = '蓝' },
    @{ Code = 'A'; Order = 3; Hex = '#9554C6'; Hue = 274; InGame = 271; Name = '紫' },
    @{ Code = 'S'; Order = 4; Hex = '#E1AA37'; Hue = 41;  InGame = 40;  Name = '金' },
    @{ Code = 'Z'; Order = 5; Hex = '#ED1E2A'; Hue = 357; InGame = 358; Name = '红' }
)
foreach ($q in $quality) {
    Invoke-Sql "INSERT INTO tbQuality (QualityCode, SortOrder, ColorHex, HueDeg, InGameHue, ColorName) VALUES ('$($q.Code)', $($q.Order), '$($q.Hex)', $($q.Hue), $($q.InGame), '$($q.Name)')"
}

$category = @('战术装备', '工业物资', '珠宝饰品', '音像文件', '收藏纪念', '日用服饰')
for ($i = 0; $i -lt $category.Count; $i++) {
    $name = $category[$i] -replace "'", "''"
    Invoke-Sql "INSERT INTO tbCategory (CategoryName, SortOrder, IconFile) VALUES ('$name', $($i + 1), '$name.png')"
}

$settings = @(
    @('SchemaVersion', '3.0', '数据库结构版本'),
    @('BoxColumns', '12', '盲盒格子列数（三种场次相同）'),
    @('BoxRows', '10', '盲盒格子行数'),
    @('BoxCells', '120', '满箱格数 = 列 × 行'),
    @('BoxMinCells', '96', '实测最少出现 96 格（穷盲盒）'),
    @('DataSource', 'dukezzz 图鉴仓库 auction-catalog.json', '藏品数据来源'),
    @('DataVersion', '3.4.0', '来源数据版本'),
    @('DropRateUnit', '待定', '爆率口径：1=1% 还是 0.01=1%，程序算之前先填'),
    @('QualityColorRule', '按色相(Hue)判别，容差±25度', '局内格子底色会被压暗30~50%，RGB不可靠；空格 S<25% 或 V<15%'),
    @('ImageMode', '文件名', 'ImageFile 存 assets\images 文件夹下的文件名')
)
foreach ($s in $settings) {
    Invoke-Sql "INSERT INTO tbSettings (SettingKey, SettingValue, Remark) VALUES ('$($s[0])', '$($s[1])', '$($s[2])')"
}

$conn.Close()
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($conn)
Write-Host "字典与配置写入完成"

# ---------- 4. 中文标题 / 下拉 / 格式（DAO）----------
$dao = New-Object -ComObject DAO.DBEngine.120
$db  = $dao.OpenDatabase($dbPath, $false, $false)

function Set-FieldProperty($field, [string]$Name, $Value, [int]$Type) {
    try { $field.Properties.Item($Name).Value = $Value }
    catch {
        try {
            $prop = $field.CreateProperty($Name, $Type, $Value)
            $field.Properties.Append($prop)
        }
        catch { Write-Warning "设置 $($field.Name).$Name 失败：$($_.Exception.Message)" }
    }
}

# dbText = 10, dbInteger = 3
try {
    $tf = $db.TableDefs.Item('tbCollection')
    $captions = [ordered]@{
        CollectionID = 'ID'
        AuctionId    = '游戏ID'
        ItemName     = '名称'
        VariantLabel = '款式'
        ImageFile    = '图片文件'
        ItemValue    = '价值'
        WidthCells   = '宽(格)'
        HeightCells  = '高(格)'
        QualityCode  = '品质'
        CategoryName = '类型'
        DropRate     = '爆率'
        ItemDesc     = '描述'
        IconSource   = '图标原路径'
        IsAnimated   = '动态图'
        Notes        = '备注'
        UpdatedAt    = '更新时间'
    }
    foreach ($k in $captions.Keys) { Set-FieldProperty $tf.Fields.Item($k) 'Caption' $captions[$k] 10 }

    $f = $tf.Fields.Item('QualityCode')
    Set-FieldProperty $f 'DisplayControl' 111 3
    Set-FieldProperty $f 'RowSourceType' 'Table/Query' 10
    Set-FieldProperty $f 'RowSource' 'SELECT QualityCode FROM tbQuality ORDER BY SortOrder' 10
    Set-FieldProperty $f 'ColumnWidths' '600' 10

    $f = $tf.Fields.Item('CategoryName')
    Set-FieldProperty $f 'DisplayControl' 111 3
    Set-FieldProperty $f 'RowSourceType' 'Table/Query' 10
    Set-FieldProperty $f 'RowSource' 'SELECT CategoryName FROM tbCategory ORDER BY SortOrder' 10
    Set-FieldProperty $f 'ColumnWidths' '3000' 10

    Set-FieldProperty $tf.Fields.Item('ItemValue') 'Format' '#,##0.00' 10
    $tf.Fields.Item('UpdatedAt').DefaultValue = 'Now()'
    $tf.Fields.Item('VariantLabel').DefaultValue = "''"
    $tf.Fields.Item('DropRate').DefaultValue = '0'

    $qcaptions = [ordered]@{ QualityCode='品质'; SortOrder='排序'; ColorHex='参考色'; HueDeg='色卡色相'; InGameHue='局内色相'; ColorName='颜色' }
    $qtf = $db.TableDefs.Item('tbQuality')
    foreach ($k in $qcaptions.Keys) { Set-FieldProperty $qtf.Fields.Item($k) 'Caption' $qcaptions[$k] 10 }

    $ccaptions = [ordered]@{ CategoryName='类型'; SortOrder='排序'; IconFile='图标文件' }
    $ctf = $db.TableDefs.Item('tbCategory')
    foreach ($k in $ccaptions.Keys) { Set-FieldProperty $ctf.Fields.Item($k) 'Caption' $ccaptions[$k] 10 }

    $db.TableDefs.Refresh()
}
catch { Write-Warning "DAO 属性设置失败：$($_.Exception.Message)" }

$db.Close()
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($db)
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($dao)

Write-Host ""
Write-Host "完成：$dbPath" -ForegroundColor Green
Write-Host "下一步：python tools\import_auction.py   （导入 355 件藏品）"
