# Установка клиента LantoChat: копирование клиента и апдейтера, ярлыки,
# контекстное меню Explorer и sparse-пакет Windows 11. Права администратора
# не требуются (установка пользовательская).
# Запуск: powershell -ExecutionPolicy Bypass -File installer\install-client.ps1
#         [-Source <dist>] [-SkipCopy]
# -SkipCopy: файлы уже распакованы (режим инсталлятора Inno Setup).
param(
    [string]$Source = "",
    [switch]$SkipCopy
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($Source -eq "") { $Source = Join-Path $root "dist" }
if (-not $SkipCopy -and -not (Test-Path (Join-Path $Source "client"))) {
    throw ("Не найден дистрибутив: " + $Source + ". Сначала выполните package.ps1.")
}

$programs = Join-Path $env:LOCALAPPDATA "Programs\LantoChat"
$clientDir = Join-Path $programs "client"
$updaterDir = Join-Path $env:LOCALAPPDATA "LantoChat\updater"

Write-Host "== Остановка запущенных копий =="
foreach ($proc in @("LantoChat.Client", "LantoChat.Updater")) {
    Get-Process $proc -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host ("  остановка " + $_.ProcessName + " (" + $_.Id + ")")
        Stop-Process -Id $_.Id -Force
    }
}
Start-Sleep -Milliseconds 800

if (-not $SkipCopy) {
    Write-Host "== Копирование файлов =="
    if (Test-Path $clientDir) { Remove-Item -Recurse -Force $clientDir }
    New-Item -ItemType Directory -Path $clientDir -Force | Out-Null
    Copy-Item -Path (Join-Path $Source "client\*") -Destination $clientDir -Recurse -Force

    # Апдейтер - в %LOCALAPPDATA%\LantoChat\updater (клиент ищет его именно там;
    # папка данных при установке НЕ очищается: settings.json/auth.json сохраняются).
    New-Item -ItemType Directory -Path $updaterDir -Force | Out-Null
    Copy-Item -Path (Join-Path $Source "updater\*") -Destination $updaterDir -Recurse -Force
    Write-Host ("  updater -> " + $updaterDir)
}

if (-not (Test-Path (Join-Path $clientDir "LantoChat.Client.exe"))) {
    throw ("Не найден " + (Join-Path $clientDir "LantoChat.Client.exe"))
}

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
Write-Host ("  рабочий стол: " + (Join-Path $desktop "LantoChat.lnk"))

Write-Host "== Контекстное меню Explorer =="
# Подпись по умолчанию - русская; клиент при запуске перепишет её под свой язык.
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
    }
}

# Деинсталлятор - рядом с установкой (для ручного удаления без инсталлятора).
# В режиме инсталлятора Inno скрипт уже лежит в Programs\LantoChat - копировать
# файл сам в себя нельзя (IOException).
$uninstaller = Join-Path $programs "uninstall-client.ps1"
$srcUn = Join-Path $PSScriptRoot "uninstall-client.ps1"
if ((Test-Path $srcUn) -and ([IO.Path]::GetFullPath($srcUn) -ne [IO.Path]::GetFullPath($uninstaller))) {
    Copy-Item -Path $srcUn -Destination $uninstaller -Force
}

Write-Host ""
Write-Host "Установка клиента завершена."
Write-Host ("  Клиент:   " + (Join-Path $clientDir "LantoChat.Client.exe"))
Write-Host ("  Удаление: powershell -ExecutionPolicy Bypass -File " + $uninstaller)
