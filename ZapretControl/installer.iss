; Zapret Control Panel 3.24.1 — Inno Setup 6
#define MyAppName "Zapret Control Panel"
#ifndef MyAppVersion
  #define MyAppVersion "3.24.1"
#endif
#define MyAppPublisher "Taeno"
#define MyAppExeName "ZapretControl.exe"

[Setup]
AppId={{C6F0B1E2-0D4A-4D8D-9F1F-4D0B2E6A7C11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion=3.24.1.0
VersionInfoCompany=Taeno
VersionInfoCopyright=© 2026 Taeno
VersionInfoProductName={#MyAppName}
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoDescription=Zapret Control Panel — сетевой обход DPI для Windows
DefaultDirName={autopf}\ZapretControl
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\installer_output
OutputBaseFilename=ZapretControl_Setup_{#MyAppVersion}
SetupIconFile=ZapretControl\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes
SetupLogging=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "..\dist\publish-win-x64\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\publish-cli-win-x64\ZapretControl.Cli.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSES\*"; DestDir: "{app}\LICENSES"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0
Name: "{group}\Удалить {#MyAppName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Removing the application also removes the Windows service it installed.
; User lists, logs and personal strategies in %APPDATA%\Zapret are intentionally preserved.
Filename: "{sys}\sc.exe"; Parameters: "stop zapret"; Flags: runhidden; RunOnceId: "StopZapretService"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM winws.exe /IM winws2.exe"; Flags: runhidden; RunOnceId: "StopZapretEngines"
Filename: "{sys}\sc.exe"; Parameters: "delete zapret"; Flags: runhidden; RunOnceId: "DeleteZapretService"
Filename: "{sys}\reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v ZapretControl.TgWsProxy /f"; Flags: runhidden; RunOnceId: "RemoveTelegramProxyAutostart"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Zapret Control"" /F"; Flags: runhidden; RunOnceId: "RemoveScheduledAutostartTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Zapret Control - Resume Pause"" /F"; Flags: runhidden; RunOnceId: "RemoveScheduledPauseResumeTask"
Filename: "{sys}\reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v ZapretControl /f"; Flags: runhidden; RunOnceId: "RemoveLegacyShellRunValue"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\logs"
