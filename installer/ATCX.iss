#define AppName "ATCX"
#define AppVersion "0.1.0"
#define AppPublisher "ATCX"
#define AppExeName "ATCX.Desktop.exe"

[Setup]
AppId={{C74C6E31-8E7A-4B85-9A71-202600000001}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\ATCX
DefaultGroupName=ATCX
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\artifacts
OutputBaseFilename=ATCX-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
UninstallDisplayIcon={app}\{#AppExeName}
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Default.isl"

[CustomMessages]\nDesktopShortcut=创建桌面快捷方式\nAdditionalOptions=附加选项\nLaunchATCX=启动 ATCX\n\n[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; GroupDescription: "{cm:AdditionalOptions}"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ATCX"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\ATCX"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchATCX}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
; Only remove files installed under {app}. User settings in LocalAppData\ATCX are intentionally preserved.
