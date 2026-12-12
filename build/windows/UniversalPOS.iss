; UniversalPOS — Windows installer (Inno Setup 6). Built by Build-WindowsInstaller.ps1; see docs/DEVELOPMENT.md §6b.
;
; The installer only copies the self-contained, unpackaged app into {app}. The app's data (encrypted
; universalpos.db, its .bak copies, the SecureStorage key file, crash.log) lives under %LOCALAPPDATA% and is
; never touched by install, upgrade or uninstall, so data survives reinstalls (CLAUDE.md §3 "never replace or
; delete the local database during an app update").
;
; AppId below must NEVER change: it is how Windows recognises an upgrade of the same app. A new AppId installs a
; second copy side by side.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir (the dotnet publish output folder) must be passed with /DSourceDir=...
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "UniversalPOS"
#define AppExe  "UniversalPOS.App.exe"

[Setup]
AppId={{6E0B3C52-8D7A-4F1E-9B2C-5A41D7E3F190}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Four Seven Technology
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
UninstallDisplayName={#AppName}
; Close a running UniversalPOS before replacing its files, and start it again afterwards.
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=UniversalPOS-Setup-{#AppVersion}-win-x64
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

; No [UninstallDelete] section on purpose: uninstalling removes program files only, never the data in %LOCALAPPDATA%.
