# 打一个可以直接解压运行的发布包
# 用法：.\build\release.ps1 -Version 1.0.0
param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$name = "ZZZGG-$Version"
$out = Join-Path $root "build\release\$name"
$publish = Join-Path $root "src\publish"

if (-not (Test-Path (Join-Path $publish "ZZZGG.exe"))) {
    throw "找不到 src\publish\ZZZGG.exe，先跑 build\publish.ps1"
}

# 旧版本目录里可能躺着你真实游玩产生的 data\（导出、统计、概率），先备份再覆盖
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $root "build\release\data-backup-$stamp"
if (Test-Path (Join-Path $out "data")) {
    Copy-Item (Join-Path $out "data") $backup -Recurse -Force
    Write-Host "已备份旧 data → $backup"
}
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $out "languages") -Force | Out-Null

# 程序和语言包
Copy-Item (Join-Path $publish "ZZZGG.exe") $out -Force
Copy-Item (Join-Path $publish "languages\*.json") (Join-Path $out "languages") -Force

# 数据：藏品图、类型图标、数据库
New-Item -ItemType Directory -Path (Join-Path $out "assets\images") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $out "assets\types") -Force | Out-Null
Copy-Item (Join-Path $root "assets\images\*") (Join-Path $out "assets\images") -Force
Copy-Item (Join-Path $root "assets\types\*") (Join-Path $out "assets\types") -Force
Copy-Item (Join-Path $root "ZZZGG.accdb") $out -Force

# 文档
Copy-Item (Join-Path $root "README.md") $out -Force
Copy-Item (Join-Path $root "LICENSE") $out -Force

$zip = Join-Path $root "build\release\$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $out -DestinationPath $zip -CompressionLevel Optimal

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "OK $zip ($mb MB)"
