; ============================================================
; AL-BARQ Desktop v1.0 Setup
; InnoSetup script — single-file offline installer
; ============================================================

#define MyAppName "AL-BARQ Desktop"
#define MyAppDisplayName "AL-BARQ Desktop — Business Management System"
#define MyAppPublisher "Y-Coding"
#define MyAppURL "https://albarq.pk"
#define MyAppExeName "ALBARQ.exe"
#define MyAppDescription "AL-BARQ Ceramics & Sanitary — Business Management System (Offline, Single-User)"
#define MyAppVersion "1.0.0"
#define MyAppCopyright "(C) 2026 Y-Coding"

[Setup]
; App identity
AppId={{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion} (Phase BI Plus v20 — Balance Fix: Manual Khata Items in Totals + Ledger)
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppCopyright={#MyAppCopyright}

; Install location
DefaultDirName={autopf}\AL-BARQ
DefaultGroupName=AL-BARQ Desktop
DisableProgramGroupPage=yes

; Output
OutputDir=installer
OutputBaseFilename=AL-BARQ-Setup-v{#MyAppVersion}-PhaseBIplus20-BalanceFix
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

; Compression
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4

; Privileges
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

; Misc
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Uninstallable=yes
CloseApplicationsFilter=ALBARQ.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
BeveledLabel=AL-BARQ Desktop v{#MyAppVersion} — Phase BI Plus v20 (Balance Fix)

[CustomMessages]
CreateDesktopIcon=Create a &desktop shortcut
RunAfterInstall=Launch AL-BARQ Desktop after installation
AppDescription=AL-BARQ Desktop v{#MyAppVersion} — Business Management System for AL-BARQ Ceramics & Sanitary. Offline, single-user, with khata (credit ledger), true cost engine, daily/monthly P&L, and FBR-compliant invoices.

[Files]
; Standalone exe (~89 MB) and its bundled files (Migrations, Models, Resources, SafeMode.bat)
Source: "publish-v20-balfix-multi\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
; Create writable data folders
Name: "{app}\Resources"
Name: "{app}\Migrations"
Name: "{localappdata}\ALBARQ"; Permissions: users-modify
Name: "{localappdata}\ALBARQ\backups"; Permissions: users-modify

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{commondesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:RunAfterInstall}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Wipe the local app data on uninstall? Default: no, keep backups.
; User can manually delete %LOCALAPPDATA%\ALBARQ if they want.
; (intentionally left empty — preserves user data)

[Code]
// Check if app is running, prompt to close
function InitializeSetup: Boolean;
var
  ResultCode: Integer;
begin
  if CheckForMutexes('{#MyAppName}-SingleInstance') then
  begin
    if MsgBox('{#MyAppName} is currently running.' + #13#10 +
              'The installer needs to close it before continuing.' + #13#10#13#10 +
              'Click OK to close the app and continue, or Cancel to abort.',
              mbConfirmation, MB_OKCANCEL) = IDOK then
    begin
      // Try to close the app gracefully
      Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(1500);
      Result := True;
    end
    else
      Result := False;
  end
  else
    Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Post-install: nothing to do — DB is created on first launch.
  end;
end;
