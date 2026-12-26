# Этап 30: упаковка LantoChat в дистрибутив (dist/).
# Собирает Release-сборки клиента, сервера и апдейтера в dist/client, dist/server, dist/updater.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\package.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot      # корень репозитория (lanto-chat)
$dist = Join-Path $root "dist"

Write-Host "== Уборка старого дистрибутива =="
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Path $dist | Out-Null

$projects = @(
    @{ Name = "client"; Project = "src/LantoChat.Client" },
    @{ Name = "server"; Project = "src/LantoChat.Server" },
    @{ Name = "updater"; Project = "src/LantoChat.Updater" }
)

foreach ($p in $projects) {
    $out = Join-Path $dist $p.Name
    Write-Host ("== publish " + $p.Project + " -> " + $p.Name + " ==")
    dotnet publish (Join-Path $root $p.Project) -c Release -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw ("publish failed: " + $p.Project) }
}

# Серверу нужен стартовый config.yaml — берём из исходников, если он там есть.
$cfgSrc = Join-Path $root "src/LantoChat.Server/config.yaml"
$cfgDst = Join-Path $dist "server/config.yaml"
if ((Test-Path $cfgSrc) -and -not (Test-Path $cfgDst)) {
    Copy-Item $cfgSrc $cfgDst
}

# Sparse-пакет контекстного меню Windows 11 (пункт «Отправить в LantoChat» в modern-меню).
# Требует Windows SDK (makeappx, signtool); без него шаг пропускается.
Write-Host "== ShellExt: sparse-пакет контекстного меню =="
& (Join-Path $PSScriptRoot "build-shellmenu.ps1") -OutDir (Join-Path $dist "client")
if ($LASTEXITCODE -ne 0) { throw "build-shellmenu failed" }

Write-Host ("Готово: " + $dist)
Get-ChildItem $dist -Directory | ForEach-Object {
    $size = (Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum
    Write-Host ("  " + $_.Name + ": " + [math]::Round($size / 1MB, 1) + " MB")
}
