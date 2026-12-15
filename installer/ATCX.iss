#define AppName "ATCX"
#ifndef AppVersion
#define AppVersion "0.1.0"
#endif
#define AppPublisher "ATCX"
#define AppExeName "ATCX.Desktop.exe"

[Setup]
AppId={{C74C6E31-8E7A-4B85-9A71-202600000001}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
SetupMutex=ATCXUnifiedSetup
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
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\versions\{#AppVersion}\{#AppExeName}
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加选项"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}\versions\{#AppVersion}"; Excludes: "SimConnect.dll,*.pfx,*.pem,*.key,.env,.env.*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ATCX"; Filename: "{app}\versions\{#AppVersion}\{#AppExeName}"
Name: "{autodesktop}\ATCX"; Filename: "{app}\versions\{#AppVersion}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\versions\{#AppVersion}\{#AppExeName}"; Description: "启动 ATCX"; Flags: postinstall nowait skipifsilent


; Inno owns the logged versioned files. Never recursively purge a user-selected folder.

[Registry]
Root: HKCU64; Subkey: "Software\ATCX\Installer"; ValueType: string; ValueName: "Previous"; ValueData: "{code:PreviousVersion}"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU64; Subkey: "Software\ATCX\Installer"; ValueType: string; ValueName: "Active"; ValueData: "{#AppVersion}"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Code]
const
  StateKey = 'Software\ATCX\Installer';
  ProductKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{C74C6E31-8E7A-4B85-9A71-202600000001}_is1';

var
  Prior: String;

function PreviousVersion(Param: String): String;
begin
  Result := Prior;
end;

function CanonicalVersion(const S: String; var V: Int64): Boolean;
begin
  Result := StrToVersion(S, V);
  if Result then Result := VersionToStr(V) = S + '.0';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Installed, Active, Request: String;
  CurrentPacked, TargetPacked, PriorPacked: Int64;
  Ordering: Integer;
begin
  Result := 'ATCX version state is invalid. Check the installed product before continuing.';
  Prior := '';
  Request := ExpandConstant('{param:ROLLBACKFROM|}');
  if not CanonicalVersion('{#AppVersion}', TargetPacked) then Exit;
  if not RegKeyExists(HKCU64, ProductKey) then
  begin
    if RegKeyExists(HKCU64, StateKey) or (Request <> '') then Exit;
    Result := '';
    Exit;
  end;

  if not RegQueryStringValue(HKCU64, ProductKey, 'DisplayVersion', Installed) then Exit;
  if not CanonicalVersion(Installed, CurrentPacked) then Exit;
  if RegKeyExists(HKCU64, StateKey) then
  begin
    if not RegQueryStringValue(HKCU64, StateKey, 'Active', Active) then Exit;
    if Active <> Installed then Exit;
    if not RegQueryStringValue(HKCU64, StateKey, 'Previous', Prior) then Exit;
    if Prior <> '' then
    begin
      if not CanonicalVersion(Prior, PriorPacked) then Exit;
      if ComparePackedVersion(PriorPacked, CurrentPacked) >= 0 then Exit;
    end;
  end
  else if Installed <> '0.1.0' then Exit; { pre-policy installer }

  Ordering := ComparePackedVersion(TargetPacked, CurrentPacked);
  Result := 'Downgrade blocked. Use the verified previous setup and /ROLLBACKFROM=<installed version>.';
  if Ordering < 0 then
  begin
    if (Request <> Installed) or (Prior <> '{#AppVersion}') then Exit;
    Prior := ''; { single-step rollback, never a chain of inferred versions }
  end
  else
  begin
    if Request <> '' then Exit;
    if Ordering > 0 then
    begin
      { A legacy package has no rollback policy. Never attest it as recoverable. }
      if RegKeyExists(HKCU64, StateKey) then Prior := Installed else Prior := '';
    end;
    { A repair preserves the previously approved rollback target. }
  end;
  Result := '';
end;
