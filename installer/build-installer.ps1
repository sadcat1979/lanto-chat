# Сборка инсталляторов LantoChat через Inno Setup 6:
#   LantoChat-Server-Setup.exe - сервер + служба LantoChatServer (права администратора);
#   LantoChat-Client-Setup.exe  - клиент + апдейтер + контекстное меню (без админа).
# Источники - dist/ (сначала выполните package.ps1). Результат - dist-installer/.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot      # корень репозитория
$dist = Join-Path $root "dist"
$issDir = Join-Path $PSScriptRoot "innosetup"
$outDir = Join-Path $root "dist-installer"

foreach ($need in @("server", "client", "updater")) {
    if (-not (Test-Path (Join-Path $dist $need))) {
        throw ("Не найден дистрибутив: " + (Join-Path $dist $need) + ". Сначала выполните package.ps1.")
    }
}

# Поиск ISCC.exe (Inno Setup 6).
$candidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
)
$iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 не найден (ISCC.exe). Установите: https://jrsoftware.org/isdl.php"
}
Write-Host ("ISCC: " + $iscc)

New-Item -ItemType Directory -Path $outDir -Force | Out-Null

foreach ($name in @("server.iss", "client.iss")) {
    $iss = Join-Path $issDir $name
    Write-Host ("== " + $name + " ==")
    & $iscc $iss
    if ($LASTEXITCODE -ne 0) { throw ("ISCC failed: " + $name) }
}

Write-Host ""
Write-Host ("Готово: " + $outDir)
Get-ChildItem $outDir -Filter "*.exe" | ForEach-Object {
    Write-Host ("  " + $_.Name + " (" + [math]::Round($_.Length / 1MB, 1) + " MB)")
}
