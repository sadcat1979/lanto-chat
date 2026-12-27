# Установка сервера LantoChat: копирование файлов и регистрация Windows-службы
# LantoChatServer с автозапуском (Automatic). Требуются права администратора:
# при ручном запуске без них скрипт сам запросит повышение через UAC.
# После установки проверяется, что служба запущена, порт слушается и /api/health отвечает.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\install-server.ps1
#         [-Source <dist>] [-InstallDir <каталог>] [-SkipCopy]
# -SkipCopy: файлы уже распакованы в InstallDir (режим инсталлятора Inno Setup).
param(
    [string]$Source = "",
    [string]$InstallDir = "",
    [switch]$SkipCopy
)
$ErrorActionPreference = "Stop"
$serviceName = "LantoChatServer"

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Повышение прав: перезапуск себя через UAC и ожидание результата.
if (-not (Test-Admin)) {
    Write-Host "Требуются права администратора - запрашиваю повышение (UAC)..."
    $psArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ('"' + $PSCommandPath + '"'))
    if ($Source -ne "") { $psArgs += @("-Source", ('"' + $Source + '"')) }
    if ($InstallDir -ne "") { $psArgs += @("-InstallDir", ('"' + $InstallDir + '"')) }
    if ($SkipCopy) { $psArgs += "-SkipCopy" }
    $p = Start-Process -FilePath "powershell.exe" -ArgumentList $psArgs -Verb RunAs -Wait -PassThru
    exit $p.ExitCode
}

$root = Split-Path -Parent $PSScriptRoot
if ($Source -eq "") { $Source = Join-Path $root "dist" }
if ($InstallDir -eq "") { $InstallDir = Join-Path $env:ProgramFiles "LantoChat\server" }
$exe = Join-Path $InstallDir "LantoChat.Server.exe"

# --- Остановка работающего сервера (нужна и при установке поверх) ---
Write-Host "== Остановка сервера =="
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne "Stopped") {
    Stop-Service -Name $serviceName -Force
    Write-Host ("  служба " + $serviceName + " остановлена")
}
Get-Process -Name "LantoChat.Server" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host ("  остановка процесса " + $_.Id)
    Stop-Process -Id $_.Id -Force
}
Start-Sleep -Milliseconds 800

# --- Файлы ---
if (-not $SkipCopy) {
    if (-not (Test-Path (Join-Path $Source "server"))) {
        throw ("Не найден дистрибутив: " + $Source + ". Сначала выполните package.ps1.")
    }
    Write-Host ("== Копирование: " + $Source + "\server -> " + $InstallDir + " ==")
    if (Test-Path $InstallDir) { Remove-Item -Recurse -Force $InstallDir }
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Copy-Item -Path (Join-Path $Source "server\*") -Destination $InstallDir -Recurse -Force
}

if (-not (Test-Path $exe)) { throw ("Не найден " + $exe) }

# --- Ярлык в меню «Пуск» ---
Write-Host "== Ярлыки =="
$programsMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "LantoChat"
New-Item -ItemType Directory -Path $programsMenu -Force | Out-Null
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut((Join-Path $programsMenu "LantoChat Server.lnk"))
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $InstallDir
$lnk.Description = "LantoChat server"
$lnk.Save()
Write-Host ("  " + (Join-Path $programsMenu "LantoChat Server.lnk"))

# --- Служба ---
Write-Host "== Служба " + $serviceName + " =="
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force
        for ($i = 0; $i -lt 20 -and (Get-Service -Name $serviceName).Status -ne "Stopped"; $i++) { Start-Sleep -Milliseconds 500 }
    }
    & sc.exe delete $serviceName | Out-Null
    # sc delete помечает службу к удалению; ждём, пока она исчезнет из SCM.
    for ($i = 0; $i -lt 20 -and (Get-Service -Name $serviceName -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        throw ("Не удалось удалить существующую службу " + $serviceName + " (возможно, она ещё занята).")
    }
}

New-Service -Name $serviceName `
    -BinaryPathName ('"' + $exe + '"') `
    -DisplayName "LantoChat Server" `
    -Description "LantoChat messenger server (REST API + WebSocket, SQLite)" `
    -StartupType Automatic | Out-Null
Write-Host "  зарегистрирована: StartupType=Automatic, binPath=" + $exe

Write-Host "== Запуск службы =="
Start-Service -Name $serviceName

# --- Проверка: служба работает ---
Write-Host "== Проверка =="
Start-Sleep -Seconds 2
$svc = Get-Service -Name $serviceName
if ($svc.Status -ne "Running") {
    throw ("Служба " + $serviceName + " не перешла в состояние Running (текущий статус: " + $svc.Status + ").")
}
Write-Host ("  служба: Running")

# Порт из config.yaml рядом с exe (по умолчанию 7800).
$port = 7800
$cfg = Join-Path $InstallDir "config.yaml"
if (Test-Path $cfg) {
    $m = Select-String -Path $cfg -Pattern "^\s*port:\s*(\d+)" | Select-Object -First 1
    if ($m) { $port = [int]$m.Matches[0].Groups[1].Value }
}

$listening = $false
for ($i = 0; $i -lt 30; $i++) {
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) { $listening = $true; break }
    Start-Sleep -Milliseconds 500
    # Служба могла упасть после старта - фиксируем сразу.
    if ((Get-Service -Name $serviceName).Status -ne "Running") { break }
}
if (-not $listening) {
    $log = Get-ChildItem (Join-Path $InstallDir "logs\server-*.log") -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($log) {
        Write-Host ("-- последние строки журнала (" + $log.Name + ") --")
        Get-Content $log.FullName -Tail 20 | ForEach-Object { Write-Host ("  " + $_) }
    }
    throw ("Порт " + $port + " не слушается - сервер не поднялся.")
}
Write-Host ("  порт " + $port + ": слушается")

$healthOk = $false
try {
    $resp = Invoke-WebRequest -Uri ("http://127.0.0.1:" + $port + "/api/health") -UseBasicParsing -TimeoutSec 10
    $healthOk = ($resp.StatusCode -eq 200 -and $resp.Content -match '"status"\s*:\s*"ok"')
} catch { $healthOk = $false }
if (-not $healthOk) { throw ("/api/health не ответил или ответил не ok на порту " + $port + ".") }
Write-Host ("  /api/health: OK")

Write-Host ""
Write-Host "Сервер установлен и работает."
Write-Host ("  Служба:  " + $serviceName + " (Automatic, Running)")
Write-Host ("  Каталог: " + $InstallDir)
Write-Host ("  Управление: Start-Service " + $serviceName + " / Stop-Service " + $serviceName)
