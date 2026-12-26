# Сборка sparse-пакета LantoChat.Shell.msix (пункт «Отправить в LantoChat» в modern-меню Windows 11).
# Требует Windows SDK (makeappx.exe, signtool.exe) и .NET SDK 8.
# Результат кладётся в папку клиента (по умолчанию dist\client):
#   LantoChat.Shell.msix + файлы COM-сервера (comhost.dll, dll, deps/runtimeconfig, en\).
# Пакет подписывается самоподписанным сертификатом CN=LantoChat (создаётся один раз в CurrentUser\My);
# сертификат (LantoChat.Shell.cer) экспортируется рядом — install.ps1 добавляет его в доверенные.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\build-shellmenu.ps1 [-OutDir <папка клиента>]
param(
    [string]$OutDir = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($OutDir -eq "") { $OutDir = Join-Path $root "dist\client" }

$extOut = Join-Path $root "src\LantoChat.ShellExt\bin\Release\net8.0-windows"
$stage = Join-Path $root "installer\obj\shellmenu"
$pkg = Join-Path $OutDir "LantoChat.Shell.msix"
# PFX с закрытым ключом подписи в дистрибутив не попадает — только на время подписи (installer\obj).
$pfx = Join-Path $root "installer\obj\shellmenu-sign.pfx"
$cer = Join-Path $OutDir "LantoChat.Shell.cer"
$pwdPlain = "lanto-shell-2026"

# Windows SDK: makeappx и signtool (ищем в установленных версиях).
$sdkRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
$sdkBin = $null
if (Test-Path $sdkRoot) {
    $sdkBin = Get-ChildItem $sdkRoot -Directory |
        Where-Object { Test-Path (Join-Path $_.FullName "x64\makeappx.exe") } |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($sdkBin) { $sdkBin = Join-Path $sdkBin.FullName "x64" }
}
if (-not $sdkBin) {
    Write-Host "Windows SDK не найден — sparse-пакет пропущен (modern-меню Windows 11 будет недоступно)."
    exit 0
}
$makeappx = Join-Path $sdkBin "makeappx.exe"
$signtool = Join-Path $sdkBin "signtool.exe"

Write-Host "== build ShellExt (Release) =="
dotnet build (Join-Path $root "src\LantoChat.ShellExt") -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "build failed" }

Write-Host "== staging =="
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
foreach ($f in @("AppxManifest.xml", "LantoChat.ShellExt.dll", "LantoChat.ShellExt.comhost.dll",
                 "LantoChat.ShellExt.deps.json", "LantoChat.ShellExt.runtimeconfig.json")) {
    Copy-Item (Join-Path $extOut $f) $stage
}
Copy-Item (Join-Path $extOut "en") (Join-Path $stage "en") -Recurse

Write-Host "== файлы COM-сервера рядом с клиентом =="
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
foreach ($f in @("LantoChat.ShellExt.dll", "LantoChat.ShellExt.comhost.dll",
                 "LantoChat.ShellExt.deps.json", "LantoChat.ShellExt.runtimeconfig.json")) {
    Copy-Item (Join-Path $extOut $f) $OutDir -Force
}
Copy-Item (Join-Path $extOut "en") (Join-Path $OutDir "en") -Recurse -Force

Write-Host "== сертификат =="
$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq "CN=LantoChat" -and $_.HasPrivateKey } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=LantoChat" `
        -FriendlyName "LantoChat Shell Menu" -CertStoreLocation "Cert:\CurrentUser\My" `
        -NotAfter (Get-Date).AddYears(10)
}
$secPwd = ConvertTo-SecureString $pwdPlain -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $secPwd | Out-Null
Export-Certificate -Cert $cert -FilePath $cer | Out-Null
Write-Host ("  thumbprint: " + $cert.Thumbprint)

Write-Host "== makeappx =="
New-Item -ItemType Directory -Path (Split-Path -Parent $pfx) -Force | Out-Null
if (Test-Path $pkg) { Remove-Item $pkg -Force }
& $makeappx pack /o /d $stage /p $pkg /nv
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

Write-Host "== sign =="
& $signtool sign /fd SHA256 /td SHA256 /f $pfx /p $pwdPlain $pkg
if ($LASTEXITCODE -ne 0) { throw "signtool failed" }
Remove-Item $pfx -Force -ErrorAction SilentlyContinue
Write-Host ("готово: " + $pkg)
