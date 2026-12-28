# Деинсталляция сервера LantoChat: остановка и удаление службы LantoChatServer,
# ярлыка и каталога установки. Перед удалением предлагается резервная копия
# данных (база SQLite и файлы) в ZIP на рабочем столе.
# Данные клиента (%APPDATA%\LantoChat и т.п.) не трогаются - это забота
# uninstall-client.ps1.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\uninstall-server.ps1
#         [-InstallDir <каталог>] [-SkipDelete] [-Backup] [-NoBackup]
# -SkipDelete: каталог не удалять (файлы удалит инсталлятор Inno Setup).
# -Backup/-NoBackup: резервная копия без вопроса (по умолчанию - спросить).
param(
    [string]$InstallDir = "",
    [switch]$SkipDelete,
    [switch]$Backup,
    [switch]$NoBackup
)
$ErrorActionPreference = "Continue"
$serviceName = "LantoChatServer"

# При тихой деинсталляции/обновлении (Inno Setup передаёт /SILENT старому unins000.exe)
# не показываем скрытый вопрос о резервной копии и не удаляем data/logs.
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

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Удаление службы требует прав администратора.
if (-not (Test-Admin)) {
    Write-Host "Требуются права администратора - запрашиваю повышение (UAC)..."
    # Окно консоли оставляем видимым: под UAC-процессом работает диалог
    # резервной копии, его нельзя терять за перенаправленным stdout.
    $psArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ('"' + $PSCommandPath + '"'))
    if ($InstallDir -ne "") { $psArgs += @("-InstallDir", ('"' + $InstallDir + '"')) }
    if ($SkipDelete) { $psArgs += "-SkipDelete" }
    if ($Backup) { $psArgs += "-Backup" }
    if ($NoBackup) { $psArgs += "-NoBackup" }
    $p = Start-Process -FilePath "powershell.exe" -ArgumentList $psArgs -Verb RunAs -Wait -PassThru
    exit $p.ExitCode
}

if ($InstallDir -eq "") { $InstallDir = Join-Path $env:ProgramFiles "LantoChat\server" }

# --- Остановка службы и процессов ---
Write-Host "== Остановка сервера =="
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
        for ($i = 0; $i -lt 20 -and (Get-Service -Name $serviceName -ErrorAction SilentlyContinue).Status -ne "Stopped"; $i++) { Start-Sleep -Milliseconds 500 }
        Write-Host ("  служба " + $serviceName + " остановлена")
    }
    & sc.exe delete $serviceName | Out-Null
    for ($i = 0; $i -lt 20 -and (Get-Service -Name $serviceName -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        Write-Host "  ВНИМАНИЕ: служба не удалилась (занята) - повторите позже."
    } else {
        Write-Host ("  служба " + $serviceName + " удалена")
    }
} else {
    Write-Host ("  служба " + $serviceName + " не установлена")
}
Get-Process -Name "LantoChat.Server" -ErrorAction SilentlyContinue | ForEach-Object {
    Stop-Process -Id $_.Id -Force
    Write-Host ("  остановлен процесс " + $_.Id)
}
Start-Sleep -Milliseconds 500

# --- Резервная копия данных (предложение) ---
$dataDir = Join-Path $InstallDir "data"
if ((Test-Path $dataDir) -and -not $NoBackup -and -not $silentUninstall) {
    $doBackup = $Backup
    if (-not $Backup) {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.Application]::EnableVisualStyles()
        $answer = [System.Windows.Forms.MessageBox]::Show(
            "Сервер LantoChat будет удалён.`n`nСоздать резервную копию данных (база SQLite и файлы) перед удалением?",
            "LantoChat - резервная копия",
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Question)
        $doBackup = ($answer -eq [System.Windows.Forms.DialogResult]::Yes)
    }
    if ($doBackup) {
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
        $dest = Join-Path ([Environment]::GetFolderPath("Desktop")) ("LantoChat-server-backup-" + $stamp + ".zip")
        Write-Host ("== Резервная копия: " + $dest + " ==")
        try {
            Compress-Archive -Path (Join-Path $InstallDir "data\*") -DestinationPath $dest -CompressionLevel Optimal -ErrorAction Stop
            $size = [math]::Round((Get-Item $dest).Length / 1MB, 1)
            Write-Host ("  готово (" + $size + " MB)")
        } catch {
            Write-Host ("  ОШИБКА создания копии: " + $_.Exception.Message)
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

# --- Ярлык ---
$programsMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat Server.lnk"
# Ярлык сервера лежит в общем каталоге меню Пуск LantoChat (его может удалять клиент).
$lnk = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat\LantoChat Server.lnk"
foreach ($path in @($lnk, $programsMenu)) {
    if (Test-Path $path) {
        Remove-Item -Force $path -ErrorAction SilentlyContinue
        Write-Host ("  удалён ярлык " + $path)
    }
}

# --- Каталог установки ---
if ($SkipDelete -and $silentUninstall) {
    # Тихая деинсталляция/обновление через Inno Setup: program-файлы удалит инсталлятор,
    # а накопленные data и logs сохраняем (иначе обновление стирает базу и вложения).
    Write-Host ("  тихая деинсталляция/обновление: данные и журналы сохраняются в " + $InstallDir)
} elseif (-not $SkipDelete) {
    if (Test-Path $InstallDir) {
        Remove-Item -Recurse -Force $InstallDir -ErrorAction SilentlyContinue
        if (Test-Path $InstallDir) {
            Write-Host ("  (частично удалена, будет дочищена: " + $InstallDir + ")")
        } else {
            Write-Host ("  удалена " + $InstallDir)
        }
    }
} else {
    # Файлы программы удалит инсталлятор; здесь дочищаем то, что он не ставил:
    # данные (data) и журналы (logs). Сам unins000 не трогаем - он ещё работает.
    Write-Host ("  дочистка данных и журналов: " + $InstallDir)
    Get-ChildItem -Path $InstallDir -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike "unins000*" } |
        ForEach-Object {
            Remove-Item -Recurse -Force $_.FullName -ErrorAction SilentlyContinue
        }
}

Write-Host "Деинсталляция сервера завершена."
exit 0
