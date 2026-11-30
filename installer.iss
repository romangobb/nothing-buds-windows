; Inno Setup script for NothingBuds (requires Inno Setup 6).
; 1) dotnet publish NothingBuds.csproj -c Release --no-self-contained -o publish
; 2) iscc installer.iss        (output: installer\NothingBuds-Setup-<version>.exe)
#define AppVersion "1.1.1"

[Setup]
AppId={{6B0F6E3C-2C5A-4B7E-9C3E-5A1B0D0E0B01}
AppName=NothingBuds
AppVersion={#AppVersion}
AppVerName=NothingBuds {#AppVersion}
AppPublisher=NothingBuds (unofficial, community)
AppComments=Local companion for Nothing and CMF earbuds. Not affiliated with Nothing Technology.
DefaultDirName={localappdata}\Programs\NothingBuds
DefaultGroupName=NothingBuds
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=installer
OutputBaseFilename=NothingBuds-Setup-{#AppVersion}
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\NothingBuds.exe
UninstallDisplayName=NothingBuds
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Close a running copy (it lives in the tray) before replacing its files.
CloseApplications=force
RestartApplications=no
ArchitecturesInstallIn64BitMode=x64compatible

[Tasks]
Name: "autostart"; Description: "Start with Windows (in the tray)"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Desktop shortcut"; GroupDescription: "Options:"; Flags: unchecked

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "*.pdb"

[Icons]
Name: "{group}\NothingBuds"; Filename: "{app}\NothingBuds.exe"
Name: "{group}\Uninstall NothingBuds"; Filename: "{uninstallexe}"
Name: "{userdesktop}\NothingBuds"; Filename: "{app}\NothingBuds.exe"; Tasks: desktopicon

[Registry]
; Same Run entry the app's own "Start with Windows" switch writes, so the two agree.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NothingBuds"; \
    ValueData: """{app}\NothingBuds.exe"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\NothingBuds.exe"; Description: "Open NothingBuds now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM NothingBuds.exe /F"; Flags: runhidden; RunOnceId: "StopApp"

[UninstallDelete]
; Settings, stats and logs in %AppData% are kept unless the user deletes them.
Type: filesandordirs; Name: "{app}"

[Code]
function HasDesktopRuntime9(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\9.*'), FindRec);
  if Result then FindClose(FindRec);
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if not HasDesktopRuntime9() then
  begin
    if MsgBox('NothingBuds needs the free .NET 9 Desktop Runtime from Microsoft, which is not installed.' + #13#10#13#10 +
              'Open the download page now? Install "Desktop Runtime 9 (x64)", then run this setup again.',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/9.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    Result := False;
  end;
end;
