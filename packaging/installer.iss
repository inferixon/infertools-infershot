#if PREPROCVER != 0x06070400
  #error Use Inno Setup 6.7.4 to build the installer.
#endif

#define AppName "InferShot"
#define AppGuid "296B8436-E8F6-4CAF-966D-49D2F7C4303B"
#define AppPublisher "inferixon"
#define AppUrl "https://github.com/inferixon/infertools-infershot"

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
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
SetupIconFile=..\assets\infershot.ico
UninstallDisplayIcon={app}\Infershot.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
OutputBaseFilename=Infershot-Setup-{#AppVersion}-x64

[Tasks]
Name: "startup"; Description: "Start InferShot with Windows"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\InferShot"; Filename: "{app}\Infershot.exe"
Name: "{group}\InferShot Settings"; Filename: "{app}\Infershot.exe"; Parameters: "--settings"
Name: "{group}\Uninstall InferShot"; Filename: "{uninstallexe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "InferShot 2"; ValueData: """{app}\Infershot.exe"""; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "InferShot 2"; Tasks: not startup; Flags: deletevalue

[Run]
Filename: "{app}\Infershot.exe"; Description: "Launch InferShot"; Flags: nowait postinstall skipifsilent

[Code]
#include "profile-data.iss"
