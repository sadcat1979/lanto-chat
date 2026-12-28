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
    @{ Name = "client"; Project = "src/LantoChat.Client"; PublishArgs = @("-r", "win-x64", "--self-contained", "false", "-p:PublishSingleFile=true", "-p:DebugType=None", "-p:DebugSymbols=false") },
    @{ Name = "server"; Project = "src/LantoChat.Server" },
    @{ Name = "updater"; Project = "src/LantoChat.Updater" }
)

# Версия публикуемых сборок берётся из версии клиентского установщика,
# чтобы отчёт клиента о своей версии всегда совпадал с версией дистрибутива.
$clientIss = Join-Path $root "installer/innosetup/client.iss"
$clientIssText = Get-Content -Raw -Encoding UTF8 -LiteralPath $clientIss
if ($clientIssText -notmatch '#define\s+MyAppVersion\s+"([0-9]+\.[0-9]+\.[0-9]+)"') {
    throw ("Не удалось прочитать MyAppVersion из " + $clientIss)
}
$releaseVersion = $Matches[1]
Write-Host ("== Версия сборки: " + $releaseVersion + " ==")

foreach ($p in $projects) {
    $out = Join-Path $dist $p.Name
    Write-Host ("== publish " + $p.Project + " -> " + $p.Name + " ==")
    $publishArgs = @((Join-Path $root $p.Project), "-c", "Release", "-o", $out, "--nologo", "-v", "q", "-p:Version=$releaseVersion")
    if ($p.PublishArgs) { $publishArgs += $p.PublishArgs }
    & dotnet publish @publishArgs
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

# Клиент публикуется одним exe (framework-dependent single-file): именно его заменяет
# апдейтер, поэтому в обновлении должны быть и код, и ресурсы, а не только apphost.
# Тот же exe и манифест встраиваются в поставку сервера: после обновления сервера
# подключённые клиенты сразу видят новую версию и обновляются автоматически.
Write-Host "== Встроенное обновление клиента для сервера =="
$clientExe = Join-Path $dist "client/LantoChat.Client.exe"
if (-not (Test-Path $clientExe)) { throw ("Не найден собранный клиент: " + $clientExe) }
$updatesDir = Join-Path $dist "server/data/updates"
New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null
$updateFileName = "LantoChat.Client-$releaseVersion.exe"
$updateExe = Join-Path $updatesDir $updateFileName
Copy-Item -LiteralPath $clientExe -Destination $updateExe -Force
$updateHash = (Get-FileHash -LiteralPath $updateExe -Algorithm SHA256).Hash.ToLowerInvariant()
$updateSize = (Get-Item -LiteralPath $updateExe).Length
$manifest = [ordered]@{
    version = $releaseVersion
    minVersion = $releaseVersion
    filename = $updateFileName
    sha256 = $updateHash
    size = $updateSize
    releasedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
    changelogRu = ("Клиент обновлён до версии " + $releaseVersion + ".")
    changelogEn = ("Client updated to version " + $releaseVersion + ".")
    protocolVersion = 1
}
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $updatesDir "manifest.json"), $manifestJson, (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("  " + $updateFileName + " (" + [math]::Round($updateSize / 1MB, 2) + " MB)")

Write-Host ("Готово: " + $dist)
Get-ChildItem $dist -Directory | ForEach-Object {
    $size = (Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum
    Write-Host ("  " + $_.Name + ": " + [math]::Round($size / 1MB, 1) + " MB")
}
