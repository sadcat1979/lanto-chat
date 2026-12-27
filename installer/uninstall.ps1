# Полное удаление LantoChat: клиент (uninstall-client.ps1) + сервер и служба
# (uninstall-server.ps1, требует прав администратора - UAC будет запрошен).
# Перед удалением каждого компонента предлагается резервная копия данных.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\uninstall.ps1 [-PurgeData]
param(
    [switch]$PurgeData
)
$ErrorActionPreference = "Continue"
$here = $PSScriptRoot

Write-Host "=== Сервер ==="
& (Join-Path $here "uninstall-server.ps1")

Write-Host ""
Write-Host "=== Клиент ==="
$clientArgs = @()
if ($PurgeData) { $clientArgs += "-PurgeData" }
& (Join-Path $here "uninstall-client.ps1") @clientArgs

Write-Host ""
Write-Host "Полное удаление LantoChat завершено."
