# Полная установка LantoChat: клиент (install-client.ps1) + сервер со службой
# (install-server.ps1, требует прав администратора - UAC будет запрошен).
# Запуск: powershell -ExecutionPolicy Bypass -File installer\install.ps1 [-Source <dist>]
param(
    [string]$Source = ""
)
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot

Write-Host "=== Клиент ==="
$clientArgs = @()
if ($Source -ne "") { $clientArgs = @("-Source", $Source) }
& (Join-Path $here "install-client.ps1") @clientArgs
if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw "install-client.ps1 завершился с ошибкой ($LASTEXITCODE)" }

Write-Host ""
Write-Host "=== Сервер ==="
$serverArgs = @()
if ($Source -ne "") { $serverArgs = @("-Source", $Source) }
& (Join-Path $here "install-server.ps1") @serverArgs
if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw "install-server.ps1 завершился с ошибкой ($LASTEXITCODE)" }

Write-Host ""
Write-Host "Полная установка LantoChat завершена."
