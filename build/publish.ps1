# 一键发布单文件版：编译 → 发布 → 把语言包放到 exe 旁边
$ErrorActionPreference = "Stop"

$here = (Resolve-Path (Split-Path -Parent $MyInvocation.MyCommand.Path)).Path
$proj = (Resolve-Path (Join-Path $here "..\src")).Path
$msbuild = "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe"
$publish = Join-Path $proj "publish"
$publishArg = $publish + "\"

if (-not (Test-Path $msbuild)) { throw "找不到 MSBuild：$msbuild" }

Get-Process ZZZGG,DukeApp -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

# 清干净，避免把上一次的 exe 又打进去
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Push-Location $proj
try {
    & $msbuild ZZZGG.csproj /t:Publish /p:Configuration=Release /p:Platform=x64 `
        /p:RuntimeIdentifier=win-x64 /p:SelfContained=false /p:PublishSingleFile=true `
        /p:IncludeAllContentForSelfExtract=true /p:PublishReadyToRun=false `
        "/p:PublishDir=$publishArg" /v:m /nologo

    if ($LASTEXITCODE -ne 0) { throw "发布失败（exit $LASTEXITCODE）" }

    # 语言包必须外挂：复制到 exe 旁边
    Copy-Item -Path (Join-Path $proj "languages") -Destination $publish -Recurse -Force

    $exe = Join-Path $publish "ZZZGG.exe"
    $size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
    Write-Output "OK $exe ($size MB)"
    Get-ChildItem $publish | Select-Object Name, Length
}
finally {
    Pop-Location
}
