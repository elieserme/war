; The installer of the desktop app (docs/12 §11), Inno Setup 6, 32 bits: per user, without
; administrator, in %LOCALAPPDATA%\Programs\decisao.net, so the automatic update runs silently
; (/VERYSILENT) without the UAC. The data of the app (database, queue, config.ini) is in
; %LOCALAPPDATA%\decisao\desktop and is not touched by the update nor by the uninstall.
; Built by tools/release.mjs: ISCC /DAppVersion=0.2.0 installer\decisao.iss

#ifndef AppVersion
  #error Pass the version: ISCC /DAppVersion=0.2.0 installer\decisao.iss
#endif

[Setup]
; The id of the app in Windows: never change it, or the update installs a second copy
AppId={{9949DC80-C2AD-48BB-A183-239DEA19E8C6}
AppName=decisao.net
AppVersion={#AppVersion}
AppVerName=decisao.net {#AppVersion}
AppPublisher=decisao.net
AppPublisherURL=https://decisao.net
VersionInfoVersion={#AppVersion}
VersionInfoProductName=decisao.net
DefaultDirName={localappdata}\Programs\decisao.net
DefaultGroupName=decisao.net
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x86compatible
OutputBaseFilename=decisao-setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\decisao.exe
UninstallDisplayName=decisao.net
; The update closes the app (Restart Manager) and opens it again itself ([Run] below)
CloseApplications=force
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar um atalho na área de trabalho"; GroupDescription: "Atalhos:"

[Files]
Source: "..\bin\i386-win32\decisao.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dll\i386-win32\sqlite3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dll\i386-win32\libcrypto-3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dll\i386-win32\libssl-3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dll\i386-win32\OPENSSL-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\decisao.net"; Filename: "{app}\decisao.exe"
Name: "{autodesktop}\decisao.net"; Filename: "{app}\decisao.exe"; Tasks: desktopicon

[Run]
; Installed by hand: the last page offers to open it
Filename: "{app}\decisao.exe"; Description: "Abrir o decisao.net"; Flags: nowait postinstall skipifsilent
; The automatic update (silent): the app opens again by itself
Filename: "{app}\decisao.exe"; Flags: nowait; Check: WizardSilent
