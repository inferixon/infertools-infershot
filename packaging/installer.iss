#if PREPROCVER != 0x06070400
  #error Use Inno Setup 6.7.4 to build the installer.
#endif

#define AppName "InferShot"
#define AppGuid "296B8436-E8F6-4CAF-966D-49D2F7C4303B"
#define AppPublisher "inferixon"
#define AppUrl "https://github.com/inferixon/infertools-infershot"
#define StartupKey "Software\Microsoft\Windows\CurrentVersion\Run"
#define StartupName "InferShot 2"
#define InteractiveUninstall "/SILENT /INFERCONFIRM"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
SetupIconFile=..\assets\infershot.ico
UninstallDisplayIcon={app}\Infershot.exe
PrivilegesRequired=lowest
UsePreviousTasks=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
OutputBaseFilename=Infershot-Setup-{#AppVersion}-x64

[Tasks]
Name: "startmenu"; Description: "Create Start menu shortcuts"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "Start InferShot with Windows"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\InferShot"; Filename: "{app}\Infershot.exe"; Tasks: startmenu
Name: "{group}\InferShot Settings"; Filename: "{app}\Infershot.exe"; Parameters: "--settings"; Tasks: startmenu
Name: "{group}\Uninstall InferShot"; Filename: "{uninstallexe}"; Parameters: "{#InteractiveUninstall}"; Tasks: startmenu
Name: "{userdesktop}\InferShot"; Filename: "{app}\Infershot.exe"; Tasks: desktopicon

[InstallDelete]
Type: files; Name: "{app}\Emoji.Wpf.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\Stfu.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\Typography.GlyphLayout.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\Typography.OpenFont.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\Svg.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\ExCSS.dll"; Check: HasPreviousPayload
Type: files; Name: "{app}\ThirdPartyLicenses\Emoji.Wpf.txt"; Check: HasPreviousPayload
Type: files; Name: "{app}\ThirdPartyLicenses\ExCSS.txt"; Check: HasPreviousPayload
Type: files; Name: "{app}\ThirdPartyLicenses\SVG.NET.txt"; Check: HasPreviousPayload
Type: files; Name: "{group}\InferShot.lnk"; Tasks: not startmenu; Check: IsExistingInstall
Type: files; Name: "{group}\InferShot Settings.lnk"; Tasks: not startmenu; Check: IsExistingInstall
Type: files; Name: "{group}\Uninstall InferShot.lnk"; Tasks: not startmenu; Check: IsExistingInstall
Type: dirifempty; Name: "{group}"; Tasks: not startmenu; Check: IsExistingInstall
Type: files; Name: "{userdesktop}\InferShot.lnk"; Tasks: not desktopicon; Check: IsExistingInstall

[Registry]
Root: HKCU; Subkey: "{#StartupKey}"; ValueType: string; ValueName: "{#StartupName}"; ValueData: "{code:StartupCommand}"; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "{#StartupKey}"; ValueType: none; ValueName: "{#StartupName}"; Tasks: not startup; Flags: deletevalue uninsdeletevalue

[Run]
Filename: "{app}\Infershot.exe"; Description: "Launch InferShot"; Flags: nowait postinstall skipifsilent

[Code]
#include "profile-data.iss"

function HasPreviousPayload: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\Infershot.exe'));
end;
