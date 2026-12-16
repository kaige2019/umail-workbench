<#
    打包内嵌的 MCP 服务端 exe（UmailMcpServer.exe）。
    产物会放到 src/UmailWorkbench/ 下，由主程序作为嵌入资源打包。
    需要 Python 3.11+，依赖见 src/umail-mcp-server/requirements.txt
#>
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$serverDir = Join-Path $root "src/umail-mcp-server"
$clientDir = Join-Path $root "src/UmailWorkbench"

Write-Host "==> 安装依赖" -ForegroundColor Cyan
Push-Location $serverDir
try {
    python -m pip install -q -r requirements.txt
    python -m pip install -q pyinstaller

    Write-Host "==> 打包 UmailMcpServer.exe" -ForegroundColor Cyan
    python -m PyInstaller --onefile --name UmailMcpServer --clean --noconfirm `
        --hidden-import=mcp.server.fastmcp `
        --hidden-import=uvicorn `
        --hidden-import=starlette.middleware.base `
        --collect-all mcp `
        umail_mcp_server.py
}
finally {
    Pop-Location
}

$built = Join-Path $serverDir "dist/UmailMcpServer.exe"
if (-not (Test-Path $built)) {
    throw "打包失败：未找到 $built"
}

Copy-Item $built (Join-Path $clientDir "UmailMcpServer.exe") -Force
$size = [math]::Round((Get-Item (Join-Path $clientDir "UmailMcpServer.exe")).Length / 1MB, 1)
Write-Host "==> 完成：$clientDir\UmailMcpServer.exe ($size MB)" -ForegroundColor Green
