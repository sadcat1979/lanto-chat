# Деинсталляция клиента LantoChat: остановка процессов, удаление ярлыков,
# контекстного меню Explorer, sparse-пакета Windows 11 и каталога установки.
# Перед удалением предлагается резервная копия данных клиента (настройки,
# авторизация, кэш, скачанные файлы) в ZIP на рабочем столе.
# Данные сервера не затрагиваются - это забота uninstall-server.ps1.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\uninstall-client.ps1
#         [-SkipDelete] [-PurgeData] [-Backup] [-NoBackup]
# -SkipDelete: каталог не удалять (файлы удалит инсталлятор Inno Setup).
# -PurgeData: удалить данные пользователя полностью (без предложения копии).
# -Backup/-NoBackup: резервная копия без вопроса (по умолчанию - спросить).
param(
    [switch]$SkipDelete,
    [switch]$PurgeData,
    [switch]$Backup,
    [switch]$NoBackup
)
$ErrorActionPreference = "Continue"

# Inno Setup при обновлении/тихой деинсталляции запускает старый unins000.exe с /SILENT
# и [UninstallRun] вызывает этот скрипт. В таком режиме нельзя показывать скрытый
# вопрос о резервной копии (инсталлятор будет выглядеть зависшим).
function Test-SilentUninstall {
    try {
        $current = Get-CimInstance Win32_Process -Filter ("ProcessId=" + $PID) -ErrorAction Stop
        for ($depth = 0; $depth -lt 5 -and $null -ne $current; $depth++) {
            $cmd = [string]$current.CommandLine
            if ($cmd -match '(^|\s)/(SILENT|VERYSILENT)(\s|$)') { return $true }
            if (-not $current.ParentProcessId) { break }
            $current = Get-CimInstance Win32_Process -Filter ("ProcessId=" + $current.ParentProcessId) -ErrorAction SilentlyContinue
        }
    } catch { }
    return $false
}
$silentUninstall = Test-SilentUninstall

$programs = Join-Path $env:LOCALAPPDATA "Programs\LantoChat"
$clientDir = Join-Path $programs "client"
$updaterDir = Join-Path $env:LOCALAPPDATA "LantoChat\updater"

Write-Host "== Остановка процессов =="
foreach ($proc in @("LantoChat.Client", "LantoChat.Updater")) {
    Get-Process $proc -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host ("  остановка " + $_.ProcessName + " (" + $_.Id + ")")
        Stop-Process -Id $_.Id -Force
    }
}
Start-Sleep -Milliseconds 800

# --- Резервная копия данных (предложение) ---
$dataDirs = @((Join-Path $env:APPDATA "LantoChat"), (Join-Path $env:LOCALAPPDATA "LantoChat"))
$existing = @($dataDirs | Where-Object { Test-Path $_ })
$downloads = Join-Path ([Environment]::GetFolderPath("UserProfile")) "Downloads\LantoChat"
if (Test-Path $downloads) { $existing += $downloads }

if ($existing.Count -gt 0 -and -not $NoBackup -and -not $PurgeData -and -not $silentUninstall) {
    $doBackup = $Backup
    if (-not $Backup) {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.Application]::EnableVisualStyles()
        $answer = [System.Windows.Forms.MessageBox]::Show(
            "Клиент LantoChat будет удалён.`n`nСоздать резервную копию данных (настройки, авторизация, кэш, скачанные файлы) перед удалением?",
            "LantoChat - резервная копия",
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Question)
        $doBackup = ($answer -eq [System.Windows.Forms.DialogResult]::Yes)
    }
    if ($doBackup) {
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
        $dest = Join-Path ([Environment]::GetFolderPath("Desktop")) ("LantoChat-client-backup-" + $stamp + ".zip")
        Write-Host ("== Резервная копия: " + $dest + " ==")
        try {
            $temp = Join-Path $env:TEMP ("lanto-backup-" + $stamp)
            New-Item -ItemType Directory -Path $temp -Force | Out-Null
            foreach ($dir in $existing) {
                $name = Split-Path $dir -Leaf
                Copy-Item -Path $dir -Destination (Join-Path $temp $name) -Recurse -Force -ErrorAction SilentlyContinue
            }
            $upd = Join-Path $temp "LantoChat\updater"
            if (Test-Path $upd) { Remove-Item -Recurse -Force $upd -ErrorAction SilentlyContinue }
            Compress-Archive -Path (Join-Path $temp "*") -DestinationPath $dest -CompressionLevel Optimal -ErrorAction Stop
            Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
            $size = [math]::Round((Get-Item $dest).Length / 1MB, 1)
            Write-Host ("  готово (" + $size + " MB)")
        } catch {
            Write-Host ("  ОШИБКА создания копии: " + $_.Exception.Message)
            Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
            $answer = [System.Windows.Forms.MessageBox]::Show(
                "Не удалось создать резервную копию:`n$($_.Exception.Message)`n`nПродолжить удаление без копии?",
                "LantoChat - ошибка",
                [System.Windows.Forms.MessageBoxButtons]::YesNo,
                [System.Windows.Forms.MessageBoxIcon]::Warning)
            if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) {
                Write-Host "Деинсталляция отменена."
                exit 1
            }
        }
    } else {
        Write-Host "== Резервная копия пропущена =="
    }
}

Write-Host "== Ярлыки =="
$desktop = [Environment]::GetFolderPath("Desktop")
$programsMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat"
foreach ($lnk in @((Join-Path $desktop "LantoChat.lnk"),
                   (Join-Path $programsMenu "LantoChat.lnk"))) {
    if (Test-Path $lnk) {
        Remove-Item -Force $lnk
        Write-Host ("  удалён " + $lnk)
    }
}
# Ярлык сервера в этом меню остаётся, если сервер не удалён.
$serverLnk = Join-Path $programsMenu "LantoChat Server.lnk"
if ((Test-Path $programsMenu) -and -not (Test-Path $serverLnk)) {
    Remove-Item -Recurse -Force $programsMenu -ErrorAction SilentlyContinue
}

Write-Host "== Контекстное меню Explorer =="
# Реестр читается через Microsoft.Win32.Registry: wildcard "*" в путях вида
# HKCU:\Software\Classes\*\shell заставляет PowerShell-провайдер обходить все
# тысячи ключей Classes (десятки секунд загрузки CPU, деинсталляция выглядит
# как зависание). Здесь "*" - литеральный ключ класса файлов.
$classes = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Software\Classes")
if ($null -ne $classes) {
    foreach ($rootName in @("*", "directory", "AllFilesystemObjects", "Folder", "Drive")) {
        # Writable-открытие обязательно: DeleteSubKeyTree требует доступ на запись.
        $root = $classes.OpenSubKey($rootName, $true)
        if ($null -eq $root) { continue }
        foreach ($parentPath in @("shell", "shellex\ContextMenuHandlers")) {
            $parent = $root.OpenSubKey($parentPath)
            if ($null -eq $parent) { continue }
            $toRemove = @($parent.GetSubKeyNames() | Where-Object { $_ -like "LantoChat*" })
            $parent.Close()
            foreach ($name in $toRemove) {
                $keyPath = $parentPath + "\" + $name
                try {
                    $root.DeleteSubKeyTree($keyPath, $false)
                    Write-Host ("  удалён HKCU:\Software\Classes\" + $rootName + "\" + $keyPath)
                } catch {
                    Write-Host ("  не удалось удалить " + $rootName + "\" + $keyPath + ": " + $_.Exception.Message)
                }
            }
        }
        $root.Close()
    }
    $classes.Close()
}

Write-Host "== Пункт меню Windows 11 (sparse-пакет) =="
Get-AppxPackage -Name "LantoChatShellMenu" -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
Write-Host "  LantoChatShellMenu удалён (если был установлен)"

# --- Апдейтер (программные файлы) ---
if (Test-Path $updaterDir) {
    Remove-Item -Recurse -Force $updaterDir -ErrorAction SilentlyContinue
    Write-Host ("  удалён " + $updaterDir)
}

# --- Каталог установки ---
if (-not $SkipDelete) {
    if (Test-Path $programs) {
        # uninstall-client.ps1 лежит в этой же папке - удаляем её в самом конце (self-delete).
        Remove-Item -Recurse -Force $programs -ErrorAction SilentlyContinue
        if (Test-Path $programs) {
            Write-Host ("  (частично удалена, будет дочищена: " + $programs + ")")
        } else {
            Write-Host ("  удалена " + $programs)
        }
    }
} else {
    # Файлы программы удалит инсталлятор; здесь дочищаем остатки (на всякий случай).
    # Сам unins000 не трогаем - он ещё работает.
    Write-Host ("  дочистка: " + $programs)
    Get-ChildItem -Path $programs -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike "unins000*" } |
        ForEach-Object {
            Remove-Item -Recurse -Force $_.FullName -ErrorAction SilentlyContinue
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
    # Кэш и временные файлы клиента удаляются всегда: они не содержат настроек
    # (settings.json/auth.json в %APPDATA%) и не восстанавливаются при
    # переустановке. Иначе после деинсталляции остаются папки кэша.
    Write-Host "== Очистка кэша и временных файлов =="
    foreach ($sub in @("cache", "temp", "updates", "logs")) {
        $dir = Join-Path (Join-Path $env:LOCALAPPDATA "LantoChat") $sub
        if (Test-Path $dir) {
            Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
            Write-Host ("  удалена " + $dir)
        }
    }
    # Если кэш был единственным содержимым - убираем и саму папку.
    $localRoot = Join-Path $env:LOCALAPPDATA "LantoChat"
    if ((Test-Path $localRoot) -and -not (Get-ChildItem $localRoot -Force -ErrorAction SilentlyContinue)) {
        Remove-Item -Force $localRoot -ErrorAction SilentlyContinue
    }
    Write-Host "== Данные пользователя сохранены (для полного удаления: uninstall-client.ps1 -PurgeData) =="
}

Write-Host "Деинсталляция клиента завершена."
exit 0
