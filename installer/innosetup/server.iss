; Инсталлятор сервера LantoChat: файлы + Windows-служба LantoChatServer (Automatic).
; Сборка: installer\build-installer.ps1 (ISCC.exe). Требует прав администратора.
#define MyAppVersion "1.0.11"
#define MyAppName "LantoChat Server"
#define MyAppExeName "LantoChat.Server.exe"

[Setup]
AppId={{C4B7E2A9-5D18-4F6E-9A3C-7B2E1D4A9C10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=LantoChat
DefaultDirName={autopf}\LantoChat\server
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
OutputBaseFilename=LantoChat-Server-Setup-{#MyAppVersion}
OutputDir=..\..\dist-installer
SetupIconFile=..\..\src\LantoChat.Client\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\..\dist\server\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\install-server.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\uninstall-server.ps1"; DestDir: "{app}"; Flags: ignoreversion

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-server.ps1"" -SkipDelete -InstallDir ""{app}"""; Flags: runhidden waituntilterminated

[Code]
// После распаковки: регистрация и запуск службы LantoChatServer с проверкой
// результата (install-server.ps1 сам проверяет Running, порт и /api/health).
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Params: String;
begin
  if CurStep = ssPostInstall then begin
    Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\install-server.ps1')
      + '" -SkipCopy -InstallDir "' + ExpandConstant('{app}') + '"';
    // SW_HIDE: окно PowerShell при штатной установке не показываем; ошибки видны в диалогах ниже.
    if not Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      MsgBox('Не удалось запустить установку службы LantoChatServer.'#13#10#13#10
        'Запустите вручную:'#13#10 + ExpandConstant('{app}\install-server.ps1'), mbError, MB_OK)
    else if ResultCode <> 0 then begin
      MsgBox('Служба LantoChatServer не установлена или не запустилась.'#13#10#13#10
        'Проверьте журнал: ' + ExpandConstant('{app}\logs') + #13#10#13#10
        'Службу можно переустановить командой:'#13#10
        + 'powershell -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\install-server.ps1') + '" -SkipCopy',
        mbError, MB_OK);
    end;
  end;
end;
