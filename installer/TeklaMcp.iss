; Tekla MCP Server installer (Inno Setup 6). Per-user install, no admin.
; Build: powershell -ExecutionPolicy Bypass -File build.ps1 -Installer   (output: dist\TeklaMcp-Setup-<version>.exe)
; Ships only TeklaMcp and its NuGet dependencies; Tekla/Trimble DLLs come from the local Tekla installation at runtime.

#ifndef AppVersion
  #define AppVersion "0.4.4"
#endif
#define BinDir "..\src\TeklaMcp\bin\Release\net48"

[Setup]
AppId={{6F0B7C1E-4E52-4E0B-9C38-2E9A6E1D7A41}
AppName=Tekla MCP Server
AppVersion={#AppVersion}
AppPublisher=TeklaMcp
DefaultDirName={localappdata}\Programs\TeklaMcp
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=TeklaMcp-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=Tekla MCP Server {#AppVersion}
UninstallDisplayIcon={app}\TeklaMcp.exe
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktop";  Description: "Register with Claude Desktop"
Name: "code";     Description: "Register with Claude Code (needs the 'claude' command)"; Flags: unchecked
Name: "readonly"; Description: "Read-only mode (block all tools that change the Tekla model)"; Flags: unchecked
Name: "rebargrades"; Description: "Add the Thai rebar grades SD40 and SR24 to Tekla's SE_Asia rebar catalog (asks for administrator rights only if rows are missing; keeps a backup)"

[Files]
Source: "{#BinDir}\*"; Excludes: "*.pdb,*.locked-*,Tekla.*.dll,Trimble.*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BinDir}\templates\*"; DestDir: "{app}\templates"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "{app}\TeklaMcp.exe"; Parameters: "--register desktop"; Tasks: desktop;  Flags: runhidden; StatusMsg: "Registering with Claude Desktop..."
Filename: "{app}\TeklaMcp.exe"; Parameters: "--register code";    Tasks: code;     Flags: runhidden; StatusMsg: "Registering with Claude Code..."
Filename: "{app}\TeklaMcp.exe"; Parameters: "--readonly on";      Tasks: readonly; Flags: runhidden

[UninstallRun]
Filename: "{app}\TeklaMcp.exe"; Parameters: "--unregister all"; Flags: runhidden; RunOnceId: "UnregisterTeklaMcp"

[Messages]
FinishedLabel=Setup has installed Tekla MCP Server.%n%nRestart Claude Desktop (Quit from the tray icon, then start it again) to load the 'tekla' server.%n%nTo check the setup, run in a terminal:%n"{app}\TeklaMcp.exe" --doctor

[Code]
{ SD40 / SR24: "check" runs without administrator rights (exit 0 = all rows there, 3 = rows missing, else no SE_Asia catalog);
  only then "add" runs elevated. Stock SE_Asia files belong to SYSTEM (Users: read only). The rows stay after uninstall (models may use them).
  A silent install never asks for administrator rights: it adds the rows only when Setup already runs as administrator, else it logs the command. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Exe: String;
  Code: Integer;
begin
  if (CurStep <> ssPostInstall) or not WizardIsTaskSelected('rebargrades') then exit;
  Exe := ExpandConstant('{app}\TeklaMcp.exe');
  if not Exec(Exe, '--rebar-grades check', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 3) then
  begin
    Log('rebar grades: check exit code ' + IntToStr(Code) + ', nothing to add');
    exit;
  end;
  if IsAdmin then
    Exec(Exe, '--rebar-grades add', '', SW_HIDE, ewWaitUntilTerminated, Code)
  else if WizardSilent then
  begin
    Log('rebar grades: rows missing; silent install without administrator rights, so not added. Run as administrator: "' + Exe + '" --rebar-grades add');
    exit;
  end
  else
    ShellExec('runas', Exe, '--rebar-grades add', '', SW_HIDE, ewWaitUntilTerminated, Code);
  { read back without administrator rights }
  if Exec(Exe, '--rebar-grades check', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    Log('rebar grades: added')
  else
    SuppressibleMsgBox('The rebar grades SD40 and SR24 were not added to Tekla''s SE_Asia rebar catalog (administrator rights refused, or the file could not be written).' + #13#10#13#10 +
                       'To add them later, run in a terminal opened as administrator:' + #13#10 + '"' + Exe + '" --rebar-grades add', mbInformation, MB_OK, IDOK);
end;

function InitializeSetup(): Boolean;
var
  Release: Cardinal;
begin
  Result := True;
  if not (RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040)) then
  begin
    MsgBox('.NET Framework 4.8 is required. Install it from Microsoft, then run this setup again.', mbCriticalError, MB_OK);
    Result := False;
    exit;
  end;
  if not RegKeyExists(HKLM64, 'SOFTWARE\Trimble\Tekla Structures\2026.0\setup') then
    Result := MsgBox('Tekla Structures 2026 was not found on this computer. The server needs it to work.' + #13#10#13#10 + 'Install anyway?',
                     mbConfirmation, MB_YESNO) = IDYES;
end;
