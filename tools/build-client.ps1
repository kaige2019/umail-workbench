<#
    打包主程序为单文件自包含 exe。
    产物：src/UmailWorkbench/bin/Release/net10.0-windows/win-x64/publish/UmailWorkbench.exe
    需要 .NET 10 SDK。打包前请确保已执行 tools/build-server.ps1。
#>
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$clientDir = Join-Path $root "src/UmailWorkbench"

$serverExe = Join-Path $clientDir "UmailMcpServer.exe"
if (-not (Test-Path $serverExe)) {
    Write-Host "==> 未找到内嵌的 UmailMcpServer.exe，先打包服务端" -ForegroundColor Yellow
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "build-server.ps1")
    if (-not (Test-Path $serverExe)) {
        throw "服务端打包失败：未找到 $serverExe"
    }
}

Push-Location $clientDir
try {
    Write-Host "==> 发布单文件 exe" -ForegroundColor Cyan
    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
}
finally {
    Pop-Location
}

$out = Join-Path $clientDir "bin/Release/net10.0-windows/win-x64/publish/UmailWorkbench.exe"
if (-not (Test-Path $out)) {
    throw "发布失败：未找到 $out"
}

$size = [math]::Round((Get-Item $out).Length / 1MB, 1)
Write-Host "==> 完成：$out ($size MB)" -ForegroundColor Green
Write-Host "    发布到 GitHub Release 时，附件名请改为 Umail工作台.exe" -ForegroundColor Yellow
