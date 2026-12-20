; Print Service — Inno Setup script for Windows 10/11 (x64)
; Built by scripts\build-installer.ps1 (defines MyAppVersion / PublishDir via /D)

#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
#endif
#ifndef MyAppNumericVersion
  #define MyAppNumericVersion MyAppVersion
#endif
#ifndef PublishDir
  #define PublishDir "..\dist\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define MyAppName "Print Service"
#define MyAppPublisher "Print Service"
#define MyAppExeName "PrintService.exe"
#define MyAppId "{{A7C8E2F1-4B5D-4E9A-9C31-8F6D2A1B0E44}"
#define MyAppUninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{A7C8E2F1-4B5D-4E9A-9C31-8F6D2A1B0E44}_is1"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\PrintService
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=PrintService-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppNumericVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
SetupMutex=PrintServiceSetupMutex
SetupLogging=yes
CloseApplications=force
RestartApplications=no
MinVersion=10.0
InfoBeforeFile=Welcome.txt
DisableWelcomePage=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; Named "desktopshortcut" (not "desktopicon") so upgrades from builds where it defaulted to unchecked get the new default.
Name: "desktopshortcut"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"
Name: "autostart"; Description: "Start Print Service when I sign in to Windows"; GroupDescription: "Startup:"; Flags: checkedonce

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\User Guide"; Filename: "{app}\docs\UserGuide.pdf"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopshortcut

[Registry]
; Startup entry (current user). The app also manages this from Settings.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PrintService"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Stop tray app and child tree before removing files (best-effort)
Filename: "{sys}\taskkill.exe"; Parameters: "/F /T /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "StopPrintService"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /T /IM PrintService.BarTender.Host.exe"; Flags: runhidden; RunOnceId: "StopBarTenderHost"

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  SingleInstanceMutex = 'Global\PrintService.Tray.SingleInstance';
  ShutdownEventName = 'Global\PrintService.Tray.Shutdown';

var
  InstalledVersion: String;

function OpenEventW(dwDesiredAccess: Cardinal; bInheritHandle: BOOL; lpName: String): THandle;
external 'OpenEventW@kernel32.dll stdcall';

function SetEvent(hEvent: THandle): BOOL;
external 'SetEvent@kernel32.dll stdcall';

function CloseHandle(hObject: THandle): BOOL;
external 'CloseHandle@kernel32.dll stdcall';

procedure StopRunningService();
var
  ShutdownEvent: THandle;
  I, ResultCode: Integer;
  TaskKill: String;
begin
  { Signal 1.1.1+ builds to exit gracefully so Playwright (node.exe) and BarTender host shut down cleanly. }
  ShutdownEvent := OpenEventW(EVENT_MODIFY_STATE, False, ShutdownEventName);
  if ShutdownEvent <> 0 then
  begin
    Log('Signaling running Print Service to shut down gracefully.');
    SetEvent(ShutdownEvent);
    CloseHandle(ShutdownEvent);
    for I := 1 to 30 do
    begin
      if not CheckForMutexes(SingleInstanceMutex) then
        Break;
      Sleep(100);
    end;
  end;

  { Force-terminate any remaining Print Service (including older 1.0.0/1.1.0 builds) and its child tree. }
  TaskKill := ExpandConstant('{sys}\taskkill.exe');
  Exec(TaskKill, '/F /T /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Log('taskkill {#MyAppExeName} exited with code ' + IntToStr(ResultCode));
  Exec(TaskKill, '/F /T /IM PrintService.BarTender.Host.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Log('taskkill PrintService.BarTender.Host.exe exited with code ' + IntToStr(ResultCode));

  for I := 1 to 20 do
  begin
    if not CheckForMutexes(SingleInstanceMutex) then
      Break;
    Sleep(100);
  end;
  Sleep(250);
end;

function GetInstalledVersion(): String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, '{#MyAppUninstallKey}', 'DisplayVersion', Result) then
    if not RegQueryStringValue(HKEY_LOCAL_MACHINE, '{#MyAppUninstallKey}', 'DisplayVersion', Result) then
      Result := '';
end;

{ Strips a SemVer pre-release suffix ("1.2.0-beta" -> "1.2.0") so StrToVersion can parse it. }
function NumericPart(const Version: String): String;
var
  P: Integer;
begin
  Result := Version;
  P := Pos('-', Result);
  if P > 0 then
    Result := Copy(Result, 1, P - 1);
end;

function InitializeSetup(): Boolean;
var
  InstalledPacked, NewPacked: Int64;
begin
  Result := True;
  InstalledVersion := GetInstalledVersion();
  if InstalledVersion = '' then
  begin
    Log('No existing installation found; installing {#MyAppVersion}.');
    Exit;
  end;

  Log('Installed version: ' + InstalledVersion + '; setup version: {#MyAppVersion}.');
  if StrToVersion(NumericPart(InstalledVersion), InstalledPacked)
    and StrToVersion(NumericPart('{#MyAppVersion}'), NewPacked)
    and (ComparePackedVersion(NewPacked, InstalledPacked) < 0) then
  begin
    Result := SuppressibleMsgBox(
      '{#MyAppName} ' + InstalledVersion + ' is already installed, which is newer than this setup ({#MyAppVersion}).'
        + #13#10#13#10 + 'Do you want to downgrade?',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) = IDYES;
  end;
end;

procedure InitializeWizard();
begin
  if InstalledVersion = '' then
    Exit;
  if InstalledVersion = '{#MyAppVersion}' then
    WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10
      + 'Version ' + InstalledVersion + ' is already installed and will be repaired.'
  else
    WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10
      + 'Installed version ' + InstalledVersion + ' will be updated to {#MyAppVersion}. Your settings are kept.';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  StopRunningService();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningService();
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    // Leave %AppData%\PrintService so settings survive reinstall.
    // Startup Run value is removed via [Registry] Flags: uninsdeletevalue when installed with autostart,
    // and also cleared below if the app wrote it later.
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PrintService');
  end;
end;
