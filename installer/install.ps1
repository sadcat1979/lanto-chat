# Этап 30: установка LantoChat (пользовательская, без прав администратора).
# Копирует клиент и сервер в %LOCALAPPDATA%\Programs\LantoChat, апдейтер — в
# %LOCALAPPDATA%\LantoChat\updater (путь, откуда его ищет клиент), создаёт ярлыки
# на рабочем столе и в меню «Пуск», регистрирует контекстное меню Explorer
# («Отправить в LantoChat») и записывает uninstall.ps1 в папку установки.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\install.ps1 [-Source <dist>]
param(
    [string]$Source = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($Source -eq "") { $Source = Join-Path $root "dist" }
if (-not (Test-Path (Join-Path $Source "client"))) {
    throw ("Не найден дистрибутив: " + $Source + ". Сначала выполните package.ps1.")
}

$programs = Join-Path $env:LOCALAPPDATA "Programs\LantoChat"
$clientDir = Join-Path $programs "client"
$serverDir = Join-Path $programs "server"
$updaterDir = Join-Path $env:LOCALAPPDATA "LantoChat\updater"

Write-Host "== Остановка запущенных копий =="
foreach ($proc in @("LantoChat.Client", "LantoChat.Server", "LantoChat.Updater")) {
    Get-Process $proc -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host ("  остановка " + $_.ProcessName + " (" + $_.Id + ")")
        Stop-Process -Id $_.Id -Force
    }
}
Start-Sleep -Milliseconds 800

Write-Host "== Копирование файлов =="
$targets = @(
    @{ Src = (Join-Path $Source "client"); Dst = $clientDir },
    @{ Src = (Join-Path $Source "server"); Dst = $serverDir }
)
foreach ($t in $targets) {
    if (Test-Path $t.Dst) { Remove-Item -Recurse -Force $t.Dst }
    New-Item -ItemType Directory -Path $t.Dst -Force | Out-Null
    Copy-Item -Path (Join-Path $t.Src "*") -Destination $t.Dst -Recurse -Force
}

# Апдейтер — в %LOCALAPPDATA%\LantoChat\updater (клиент ищет его именно там;
# папка данных при установке НЕ очищается: settings.json/auth.json сохраняются).
New-Item -ItemType Directory -Path $updaterDir -Force | Out-Null
Copy-Item -Path (Join-Path $Source "updater\*") -Destination $updaterDir -Recurse -Force
Write-Host ("  updater -> " + $updaterDir)

Write-Host "== Ярлыки =="
$shell = New-Object -ComObject WScript.Shell

$desktop = [Environment]::GetFolderPath("Desktop")
$programsMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat"
New-Item -ItemType Directory -Path $programsMenu -Force | Out-Null

# Ярлык клиента: рабочий стол + меню «Пуск».
$lnk = $shell.CreateShortcut((Join-Path $desktop "LantoChat.lnk"))
$lnk.TargetPath = Join-Path $clientDir "LantoChat.Client.exe"
$lnk.WorkingDirectory = $clientDir
$lnk.Description = "LantoChat - messenger for LAN"
$lnk.Save()

$lnk = $shell.CreateShortcut((Join-Path $programsMenu "LantoChat.lnk"))
$lnk.TargetPath = Join-Path $clientDir "LantoChat.Client.exe"
$lnk.WorkingDirectory = $clientDir
$lnk.Description = "LantoChat - messenger for LAN"
$lnk.Save()

# Ярлык сервера — только в меню «Пуск» (сервер запускается вручную).
$lnk = $shell.CreateShortcut((Join-Path $programsMenu "LantoChat Server.lnk"))
$lnk.TargetPath = Join-Path $serverDir "LantoChat.Server.exe"
$lnk.WorkingDirectory = $serverDir
$lnk.Description = "LantoChat server"
$lnk.Save()

Write-Host ("  рабочий стол: " + (Join-Path $desktop "LantoChat.lnk"))
Write-Host ("  меню Пуск: " + $programsMenu)

Write-Host "== Контекстное меню Explorer =="
# Подпись по умолчанию — русская; клиент при запуске перепишет её под свой язык.
$exe = Join-Path $clientDir "LantoChat.Client.exe"
foreach ($cls in @("*\shell\LantoChatSend", "directory\shell\LantoChatSend")) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\Classes\" + $cls)
    $key.SetValue("MUIVerb", "Отправить в LantoChat")
    $key.SetValue("Icon", $exe)
    $cmd = $key.CreateSubKey("command")
    $cmd.SetValue("", ('"' + $exe + '" --send "%1"'))
    $cmd.Close()
    $key.Close()
}
Write-Host "  зарегистрировано: Software\Classes\*\shell\LantoChatSend и directory\shell\LantoChatSend"

# Старые пункты от предыдущих версий (любые ключи LantoChat* в ветках меню, кроме канонического).
foreach ($base in @("*\shell", "directory\shell", "*\shellex\ContextMenuHandlers", "directory\shellex\ContextMenuHandlers")) {
    $path = "HKCU:\Software\Classes\" + $base
    if (-not (Test-Path $path)) { continue }
    foreach ($name in (Get-ChildItem $path -ErrorAction SilentlyContinue | Select-Object -ExpandProperty PSChildName)) {
        if ($name -like "LantoChat*" -and $name -ne "LantoChatSend") {
            Remove-Item -Recurse -Force (Join-Path $path $name) -ErrorAction SilentlyContinue
            Write-Host ("  удалён старый пункт: " + $base + "\" + $name)
        }
    }
}

# Modern-меню Windows 11: sparse-пакет LantoChatShellMenu (IExplorerCommand).
$shellPkg = Join-Path $clientDir "LantoChat.Shell.msix"
if (Test-Path $shellPkg) {
    Write-Host "== Пункт меню Windows 11 (sparse-пакет) =="
    Get-AppxPackage -Name "LantoChatShellMenu" -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
    $installed = $false
    try {
        Add-AppxPackage -Path $shellPkg -ExternalLocation $clientDir
        $installed = $true
    } catch {
        # Самоподписанный сертификат пакета должен быть доверенным: пробуем добавить в пользовательское хранилище.
        $cer = Join-Path $clientDir "LantoChat.Shell.cer"
        if (Test-Path $cer) {
            try {
                Import-Certificate -FilePath $cer -CertStoreLocation Cert:\CurrentUser\TrustedPeople | Out-Null
                Add-AppxPackage -Path $shellPkg -ExternalLocation $clientDir
                $installed = $true
            } catch { }
        }
    }
    if ($installed) {
        Write-Host "  установлен LantoChatShellMenu (пункт виден в меню Windows 11)"
    } else {
        Write-Host "  ВНИМАНИЕ: пакет не установлен (сертификат не доверен). В Windows 11 пункт будет только в «Показать дополнительные параметры»."
        Write-Host "  Чтобы включить modern-пункт, импортируйте LantoChat.Shell.cer в доверенные (от имени администратора) и переустановите."
    }
}

Write-Host "== Удаление (uninstall.ps1) =="
$uninstaller = Join-Path $programs "uninstall.ps1"
Copy-Item -Path (Join-Path $PSScriptRoot "uninstall.ps1") -Destination $uninstaller -Force
Write-Host ("  " + $uninstaller)

Write-Host ""
Write-Host "Установка завершена."
Write-Host ("  Клиент:   " + (Join-Path $clientDir "LantoChat.Client.exe"))
Write-Host ("  Сервер:   " + (Join-Path $serverDir "LantoChat.Server.exe"))
Write-Host ("  Удаление: powershell -ExecutionPolicy Bypass -File " + $uninstaller)
