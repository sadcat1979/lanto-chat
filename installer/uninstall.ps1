# Этап 30: удаление LantoChat.
# Останавливает процессы, удаляет ярлыки, контекстное меню Explorer и папку установки.
# Данные пользователя (%APPDATA%\LantoChat, %LOCALAPPDATA%\LantoChat, Downloads\LantoChat)
# сохраняются, пока не указан ключ -PurgeData.
# Запуск: powershell -ExecutionPolicy Bypass -File uninstall.ps1 [-PurgeData]
param(
    [switch]$PurgeData
)
$ErrorActionPreference = "Continue"
$programs = Join-Path $env:LOCALAPPDATA "Programs\LantoChat"

Write-Host "== Остановка процессов =="
foreach ($proc in @("LantoChat.Client", "LantoChat.Server", "LantoChat.Updater")) {
    Get-Process $proc -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host ("  остановка " + $_.ProcessName + " (" + $_.Id + ")")
        Stop-Process -Id $_.Id -Force
    }
}
Start-Sleep -Milliseconds 800

Write-Host "== Ярлыки =="
$desktop = [Environment]::GetFolderPath("Desktop")
$programsMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat"
foreach ($lnk in @((Join-Path $desktop "LantoChat.lnk"),
                   (Join-Path $programsMenu "LantoChat.lnk"),
                   (Join-Path $programsMenu "LantoChat Server.lnk"))) {
    if (Test-Path $lnk) {
        Remove-Item -Force $lnk
        Write-Host ("  удалён " + $lnk)
    }
}
if (Test-Path $programsMenu) { Remove-Item -Recurse -Force $programsMenu }

Write-Host "== Контекстное меню Explorer =="
foreach ($cls in @("*\shell\LantoChatSend", "directory\shell\LantoChatSend")) {
    $path = "HKCU:\Software\Classes\" + $cls
    if (Test-Path $path) {
        Remove-Item -Recurse -Force $path
        Write-Host ("  удалён " + $path)
    }
}

Write-Host "== Папка установки =="
if (Test-Path $programs) {
    # uninstall.ps1 лежит в этой же папке — удаляем её в самом конце (self-delete).
    Remove-Item -Recurse -Force $programs -ErrorAction SilentlyContinue
    if (Test-Path $programs) {
        Write-Host ("  (частично удалена, будет дочищена: " + $programs + ")")
    } else {
        Write-Host ("  удалена " + $programs)
    }
}

if ($PurgeData) {
    Write-Host "== Данные пользователя (-PurgeData) =="
    foreach ($dir in @((Join-Path $env:APPDATA "LantoChat"),
                      (Join-Path $env:LOCALAPPDATA "LantoChat"),
                      (Join-Path ([Environment]::GetFolderPath("UserProfile")) "Downloads\LantoChat"))) {
        if (Test-Path $dir) {
            Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
            Write-Host ("  удалена " + $dir)
        }
    }
} else {
    Write-Host "== Данные пользователя сохранены (для полного удаления: uninstall.ps1 -PurgeData) =="
}

Write-Host "Удаление завершено."
