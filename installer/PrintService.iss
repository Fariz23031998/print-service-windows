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
CloseApplications=yes
RestartApplications=no
MinVersion=10.0
InfoBeforeFile=Welcome.txt
DisableWelcomePage=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "autostart"; Description: "Start Print Service when I sign in to Windows"; GroupDescription: "Startup:"; Flags: checkedonce

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\User Guide"; Filename: "{app}\docs\USER_GUIDE.md"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Startup entry (current user). The app also manages this from Settings.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PrintService"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Stop tray app before removing files (best-effort)
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#MyAppExeName} /F"; Flags: runhidden; RunOnceId: "StopPrintService"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM PrintService.BarTender.Host.exe /F"; Flags: runhidden; RunOnceId: "StopBarTenderHost"

[Code]
var
  InstalledVersion: String;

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

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Leave %AppData%\PrintService so settings survive reinstall.
    // Startup Run value is removed via [Registry] Flags: uninsdeletevalue when installed with autostart,
    // and also cleared below if the app wrote it later.
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PrintService');
  end;
end;
