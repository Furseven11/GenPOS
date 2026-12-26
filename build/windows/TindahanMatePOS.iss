; TindahanMate POS (code name UniversalPOS) — Windows installer (Inno Setup 6). Built by Build-WindowsInstaller.ps1; see docs/DEVELOPMENT.md §6b.
; The exe keeps its code name UniversalPOS.App.exe and the data folder is unchanged by the rename (Sprint 08c).
;
; The installer only copies the self-contained, unpackaged app into {app}. The app's data (encrypted
; universalpos.db, its .bak copies, the SecureStorage key file, crash.log) lives under %LOCALAPPDATA% and is
; never touched by install, upgrade or uninstall, so data survives reinstalls (CLAUDE.md §3 "never replace or
; delete the local database during an app update").
;
; AppId below must NEVER change: it is how Windows recognises an upgrade of the same app. A new AppId installs a
; second copy side by side. That is what /DBeta does on purpose (docs/BETA.md): the Beta app has its own AppId, name and
; folder, which must never change either.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir (the dotnet publish output folder) must be passed with /DSourceDir=...
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#ifdef Beta
  #define AppGuid    "{{0B7B5B0E-6A0F-4C57-8C0E-2F9D3A61C7B4}"
  #define AppName    "TindahanMate Beta"
  #define AppExe     "UniversalPOS.App.Beta.exe"
  #define FilePrefix "TindahanMateBeta"
  #define IconFile   "tindahanmate-beta.ico"
#else
  #define AppGuid    "{{6E0B3C52-8D7A-4F1E-9B2C-5A41D7E3F190}"
  #define AppName    "TindahanMate POS"
  #define AppExe     "UniversalPOS.App.exe"
  #define FilePrefix "TindahanMatePOS"
  #define IconFile   "tindahanmate.ico"
#endif

[Setup]
AppId={#AppGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Fourseventechnology.com
AppPublisherURL=https://fourseventechnology.com
AppComments=Your trusted partner in every sale.
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install by default (no admin prompt); the user can still choose "all users" in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile={#IconFile}
; An earlier test build may have installed into ...\UniversalPOS: Inno Setup keeps that folder on upgrade (same AppId).
UsePreviousAppDir=yes
UninstallDisplayName={#AppName}
; Close a running TindahanMate POS before replacing its files, and start it again afterwards.
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename={#FilePrefix}-Setup-{#AppVersion}-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; In-app update (silent setup started by the app, docs/DEVELOPMENT.md §6c): open the app again when done.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: WizardSilent

; No [UninstallDelete] section on purpose: uninstalling removes program files only, never the data in %LOCALAPPDATA%.
