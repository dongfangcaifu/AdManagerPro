param([string]$Configuration = "Release")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out  = Join-Path $root "artifacts"

Write-Host "=== 1. 清理 artifacts ===" -ForegroundColor Yellow
if (Test-Path $out) {
    Get-ChildItem $out -Recurse -Force | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
} else {
    New-Item -ItemType Directory -Force -Path $out | Out-Null
}

Write-Host "=== 2. 还原 + 构建 ===" -ForegroundColor Yellow
dotnet restore (Join-Path $root "AdManagerPro.sln")
if ($LASTEXITCODE -ne 0) { throw "restore 失败" }
dotnet build   (Join-Path $root "AdManagerPro.sln") -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "build 失败" }

Write-Host "=== 3. 发布 Desktop（自包含） ===" -ForegroundColor Yellow
dotnet publish (Join-Path $root "src\AdManagerPro.Desktop\AdManagerPro.Desktop.csproj") `
    -c $Configuration -r win-x64 --self-contained true -o (Join-Path $out "desktop")
if ($LASTEXITCODE -ne 0) { throw "Desktop 发布失败" }

Write-Host "=== 4. 发布 Service（自包含） ===" -ForegroundColor Yellow
dotnet publish (Join-Path $root "src\AdManagerPro.Service\AdManagerPro.Service.csproj") `
    -c $Configuration -r win-x64 --self-contained true -o (Join-Path $out "service")
if ($LASTEXITCODE -ne 0) { throw "Service 发布失败" }

Write-Host "=== 5. 编译安装包 ===" -ForegroundColor Yellow
$isccCandidates = @(
    "D:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "未找到 ISCC.exe，请安装 Inno Setup 7" }
& $iscc (Join-Path $PSScriptRoot "installer.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败" }

Write-Host ""
Write-Host "=== 构建完成，产物列表 ===" -ForegroundColor Green
Get-ChildItem $out -Filter "*.exe" | Select-Object Name, @{N='大小(MB)';E={[math]::Round($_.Length/1MB, 1)}}
Write-Host ""
Write-Host "安装包路径: $out\ADManagerPro-Setup.exe" -ForegroundColor Cyan