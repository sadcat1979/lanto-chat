; Инсталлятор клиента LantoChat: файлы, ярлыки, контекстное меню Explorer и
; sparse-пакет Windows 11. Пользовательская установка без прав администратора.
; Сборка: installer\build-installer.ps1 (ISCC.exe).
#define MyAppVersion "1.0.10"
#define MyAppName "LantoChat"
#define MyAppExeName "LantoChat.Client.exe"

[Setup]
AppId={{9D1F6B42-37A5-4C8B-B6E0-5A8C2E7F1101}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=LantoChat
DefaultDirName={localappdata}\Programs\LantoChat
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=LantoChat-Client-Setup-{#MyAppVersion}
OutputDir=..\..\dist-installer
SetupIconFile=..\..\src\LantoChat.Client\Assets\app.ico
UninstallDisplayIcon={app}\client\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\..\dist\client\*"; DestDir: "{app}\client"; Flags: recursesubdirs ignoreversion
Source: "..\..\dist\updater\*"; DestDir: "{localappdata}\LantoChat\updater"; Flags: recursesubdirs ignoreversion
Source: "..\install-client.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\uninstall-client.ps1"; DestDir: "{app}"; Flags: ignoreversion

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-client.ps1"" -SkipDelete"; Flags: runhidden waituntilterminated

[Code]
// После распаковки: ярлыки, контекстное меню Explorer и sparse-пакет Windows 11.
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Params: String;
begin
  if CurStep = ssPostInstall then begin
    Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\install-client.ps1') + '" -SkipCopy';
    // SW_HIDE: окно PowerShell при штатной установке не показываем; ошибки видны в диалогах ниже.
    if not Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      MsgBox('Не удалось завершить настройку клиента.'#13#10#13#10
        'Запустите вручную:'#13#10 + ExpandConstant('{app}\install-client.ps1'), mbError, MB_OK)
    else if ResultCode <> 0 then
      MsgBox('Настройка клиента завершилась с ошибкой.'#13#10#13#10
        'Повторите:'#13#10 + 'powershell -ExecutionPolicy Bypass -File "'
        + ExpandConstant('{app}\install-client.ps1') + '" -SkipCopy', mbError, MB_OK);
  end;
end;
