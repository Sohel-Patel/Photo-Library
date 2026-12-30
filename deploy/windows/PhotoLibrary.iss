; PhotoLibrary server installer (task 4.1c), Inno Setup 6.
; Build it with deploy\windows\build-installer.ps1 (it passes the version and the folders); do not compile it by hand.
;
; What it does (and undoes on uninstall):
;   - copies the self-contained server (artifacts\windows\server, from publish.ps1) to %ProgramFiles%\PhotoLibrary
;   - with it, in the folder "ffmpeg": our own small FFmpeg, its source, its licences and the notice (task 4.8c). The server
;     looks there by itself. An update over an older install adds it; uninstall removes it with the program
;   - the Windows service "PhotoLibrary": Automatic (Delayed Start), runs as the limited virtual account
;     NT SERVICE\PhotoLibrary, recovery "restart after 5 s" on the first failure and after 60 s on later ones, and
;     "sc failureflag 1": the server stops with exit code 3 after the setup wizard so the service manager starts it again
;   - the Event Log source "PhotoLibrary" (Application log) for the server's fatal-stop line
;   - ONE firewall rule for the two ports (the port, and the port for encrypted connections, task 5.4h), PRIVATE networks only
;     (never Public or Domain)
;   - a second firewall rule, "PhotoLibrary discovery" (task 4.9c): UDP 5353, PRIVATE networks and the LOCAL SUBNET only, so
;     phones can find the server again when its address changed
;   - Modify rights for the service account on %ProgramData%\PhotoLibrary (config file + start-up log)
;   - a Start menu entry "PhotoLibrary \ Reset the admin password" (task 4.10e): it runs "PhotoLibrary.Server.exe
;     reset-admin-password", which asks for Administrator itself; the uninstall removes it
;   - uninstall: stops and deletes the service, deletes the firewall rules, the Event Log source, the folder rights and
;     the Windows profile of the service account (remove-service-profile.ps1);
;     it NEVER deletes the photo library or the config file.

#ifndef AppVersion
  #error AppVersion is missing. Build with deploy\windows\build-installer.ps1 (it reads Version from Directory.Build.props).
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\windows\server"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\windows"
#endif

; The same names as in the server's code (WindowsServiceSetup.ServiceName, WindowsEventLogWriter.Source); a test checks it.
#define AppName "PhotoLibrary"
#define ServiceName "PhotoLibrary"
#define ServiceAccount "NT SERVICE\PhotoLibrary"
#define EventSource "PhotoLibrary"
#define FirewallRuleName "PhotoLibrary"
#define DiscoveryRuleName "PhotoLibrary discovery"
; The Windows task that remove-service-profile.ps1 makes when the profile can only go at the next restart; a test checks the name.
#define ProfileTaskName "PhotoLibrary profile clean-up"
#define ExeName "PhotoLibrary.Server.exe"
; The Start menu entry of the admin password reset (task 4.10e) and the word that starts it (AdminPasswordReset.Command); a test checks both.
#define ResetShortcutName "Reset the admin password"
#define ResetCommand "reset-admin-password"
; The default port of appsettings.json; a test checks it.
#define DefaultPort "5080"
; The port for encrypted connections, also from appsettings.json (task 5.4h); a test checks it. 0 = switched off.
#define DefaultHttpsPort "5443"

[Setup]
AppId={{6DD7BCDC-E4F0-4C87-89BC-47AE647EA04F}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
UninstallDisplayName={#AppName} server
UninstallDisplayIcon={app}\{#ExeName}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; The Start menu folder of the reset entry in [Icons] (no page asks for it).
DefaultGroupName={#AppName}
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=PhotoLibrary-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The service is stopped by the code below; Windows' "close applications" page is not needed.
CloseApplications=no
SetupLogging=yes

[Messages]
UninstalledAll=%1 was removed from your computer.%n%nYour photos and videos (the library folder) and the settings in the ProgramData\PhotoLibrary folder were NOT deleted. Installing PhotoLibrary again finds them.

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The uninstaller runs it before the program files are removed.
Source: "remove-service-profile.ps1"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; An update with a newer FFmpeg must not leave the older source or licence files beside the new program.
Type: filesandordirs; Name: "{app}\ffmpeg\source"
Type: filesandordirs; Name: "{app}\ffmpeg\licenses"

[Dirs]
; The config file and the start-up log live here. Never removed: it holds the settings (where the library is).
Name: "{commonappdata}\PhotoLibrary"; Flags: uninsneveruninstall

[Registry]
; The Event Log source (what EventLog.CreateEventSource would write; a limited service account cannot create it itself).
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\{#EventSource}"; ValueType: expandsz; ValueName: "EventMessageFile"; ValueData: "%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll"; Flags: uninsdeletekey

[Icons]
; Task 4.10e: the way back in when the admin password is forgotten. The program asks for Administrator itself (one UAC prompt).
Name: "{group}\{#ResetShortcutName}"; Filename: "{app}\{#ExeName}"; Parameters: "{#ResetCommand}"; WorkingDir: "{app}"; Comment: "Set a new password for the PhotoLibrary admin account (needs Administrator)"

[Run]
Filename: "http://localhost:{code:GetPort}/"; Description: "Open the setup page in the browser"; Flags: postinstall shellexec nowait skipifsilent runasoriginaluser

[Code]
const
  ServiceDoesNotExist = 1060;
  { Service states as numbers (the Windows service state codes); "sc query" prints them in every language. }
  ServiceStopped = 1;
  ServiceRunning = 4;

var
  PortPage: TInputQueryWizardPage;
  ChosenPort: String;
  ChosenHttpsPort: String;
  Problems: String;

function ConfigFile: String;
begin
  Result := ExpandConstant('{commonappdata}\PhotoLibrary\config.json');
end;

function DataFolder: String;
begin
  Result := ExpandConstant('{commonappdata}\PhotoLibrary');
end;

function AppExe: String;
begin
  Result := ExpandConstant('{app}\{#ExeName}');
end;

function Sc: String;
begin
  Result := ExpandConstant('{sys}\sc.exe');
end;

function Netsh: String;
begin
  Result := ExpandConstant('{sys}\netsh.exe');
end;

function Schtasks: String;
begin
  Result := ExpandConstant('{sys}\schtasks.exe');
end;

function Icacls: String;
begin
  Result := ExpandConstant('{sys}\icacls.exe');
end;

{ Runs a Windows tool hidden and returns its exit code (-1 if it could not start). Everything goes to the setup log. }
function RunTool(const Tool, Params: String): Integer;
begin
  Log('Running: ' + Tool + ' ' + Params);
  if not Exec(Tool, Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
  Log('Exit code: ' + IntToStr(Result));
end;

{ Runs a tool; a non-zero exit code is remembered and shown at the end (the setup log has the details). }
procedure RunStep(const Tool, Params, What: String);
begin
  if RunTool(Tool, Params) <> 0 then
    Problems := Problems + #13#10 + '- ' + What;
end;

function IsValidPort(const Value: String): Boolean;
var
  I, Number: Integer;
begin
  Result := (Length(Value) >= 1) and (Length(Value) <= 5);
  for I := 1 to Length(Value) do
    if (Value[I] < '0') or (Value[I] > '9') then
      Result := False;
  if Result then
  begin
    Number := StrToIntDef(Value, 0);
    Result := (Number >= 1) and (Number <= 65535);
  end;
end;

{ The port for encrypted connections: a port number, or 0 (switched off). }
function IsValidHttpsPort(const Value: String): Boolean;
begin
  Result := (Value = '0') or IsValidPort(Value);
end;

{ Finds "<Name>": <number> in the config file (any letter case). Empty when the file or the setting is missing. }
function NumberFromConfig(const Name: String): String;
var
  Text: AnsiString;
  Lower: String;
  P: Integer;
begin
  Result := '';
  if not LoadStringFromFile(ConfigFile, Text) then
    Exit;
  Lower := Lowercase(String(Text));
  P := Pos('"' + Lowercase(Name) + '"', Lower);
  if P = 0 then
    Exit;
  P := P + Length(Name) + 2;
  while (P <= Length(Lower)) and ((Lower[P] = ' ') or (Lower[P] = #9) or (Lower[P] = #13) or (Lower[P] = #10) or (Lower[P] = ':')) do
    P := P + 1;
  while (P <= Length(Lower)) and (Lower[P] >= '0') and (Lower[P] <= '9') do
  begin
    Result := Result + Lower[P];
    P := P + 1;
  end;
end;

function PortFromConfig: String;
begin
  Result := NumberFromConfig('Port');
  if not IsValidPort(Result) then
    Result := '';
end;

{ The port for encrypted connections: the one in an existing config file, else /HTTPSPORT=. A config file without it (an update from
  0.5.0 or older) means the server's own default, so that port is opened too. The config file itself is not changed. }
function DecideHttpsPort: String;
begin
  if FileExists(ConfigFile) then
  begin
    Result := NumberFromConfig('HttpsPort');
    if not IsValidHttpsPort(Result) then
      Result := '{#DefaultHttpsPort}';
  end
  else
    Result := ExpandConstant('{param:HTTPSPORT|{#DefaultHttpsPort}}');
end;

{ The port: the one in an existing config file (an upgrade or a reinstall keeps it), else the one chosen on the page. }
function DecidePort: String;
begin
  if FileExists(ConfigFile) then
  begin
    Result := PortFromConfig;
    if Result = '' then
      Result := '{#DefaultPort}';
  end
  else
    Result := Trim(PortPage.Values[0]);
end;

function GetPort(Param: String): String;
begin
  Result := ChosenPort;
end;

function InitializeSetup: Boolean;
var
  PortParam, HttpsPortParam: String;
begin
  { /PORT=<number> on the command line (for a silent install, e.g. check 4.1 Part B). }
  PortParam := ExpandConstant('{param:PORT|{#DefaultPort}}');
  Result := IsValidPort(PortParam);
  if not Result then
    SuppressibleMsgBox('/PORT=' + PortParam + ' is not a port number (1 to 65535).', mbError, MB_OK, IDOK);
  { /HTTPSPORT=<number>: the port for encrypted connections on a first install; 0 switches them off. }
  HttpsPortParam := ExpandConstant('{param:HTTPSPORT|{#DefaultHttpsPort}}');
  if Result and not IsValidHttpsPort(HttpsPortParam) then
  begin
    Result := False;
    SuppressibleMsgBox('/HTTPSPORT=' + HttpsPortParam + ' is not a port number (1 to 65535, or 0 for "off").', mbError, MB_OK, IDOK);
  end;
end;

procedure InitializeWizard;
begin
  PortPage := CreateInputQueryPage(wpSelectDir, 'Network port',
    'Which port should the server use?',
    'Phones and browsers on your home network reach the server at this port. Keep {#DefaultPort} unless another program already uses it.');
  PortPage.Add('Port (1 to 65535):', False);
  PortPage.Values[0] := ExpandConstant('{param:PORT|{#DefaultPort}}');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  { With a config file (upgrade or reinstall) the port is already set there; it is never changed by the installer. }
  Result := (PageID = PortPage.ID) and FileExists(ConfigFile);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = PortPage.ID) and not IsValidPort(Trim(PortPage.Values[0])) then
  begin
    MsgBox('Please type a port number from 1 to 65535 (the default is {#DefaultPort}).', mbError, MB_OK);
    Result := False;
  end;
end;

function ServiceExists: Boolean;
begin
  Result := RunTool(Sc, 'query {#ServiceName}') <> ServiceDoesNotExist;
end;

{ The service state as a NUMBER from "sc query" (the line "STATE : 4  <word>"): 1 = stopped, 4 = running.
  The number is the same on every Windows language; the word after it is not used. -1 when it cannot be read. }
function ServiceState: Integer;
var
  Output: TExecOutput;
  Code, I, P: Integer;
  Line, Digits: String;
begin
  Result := -1;
  if not ExecAndCaptureOutput(Sc, 'query {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, Code, Output) then
    Exit;
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do
  begin
    Line := Output.StdOut[I];
    P := Pos(':', Line);
    if (P > 0) and (Trim(Copy(Line, 1, P - 1)) = 'STATE') then
    begin
      Line := Trim(Copy(Line, P + 1, Length(Line)));
      Digits := '';
      P := 1;
      while (P <= Length(Line)) and (Line[P] >= '0') and (Line[P] <= '9') do
      begin
        Digits := Digits + Line[P];
        P := P + 1;
      end;
      Result := StrToIntDef(Digits, -1);
      Log('Service state: ' + IntToStr(Result));
      Exit;
    end;
  end;
end;

function ServiceIs(State: Integer): Boolean;
begin
  Result := ServiceState = State;
end;

function WaitForService(State: Integer; Seconds: Integer): Boolean;
var
  I: Integer;
begin
  for I := 1 to Seconds do
  begin
    if ServiceIs(State) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(1000);
  end;
  Result := ServiceIs(State);
end;

{ Stops the service (if it exists) and waits until it really stopped, so its files can be replaced or removed. }
function StopServiceAndWait: Boolean;
begin
  Result := True;
  if not ServiceExists then
    Exit;
  if not ServiceIs(ServiceStopped) then
  begin
    RunTool(Sc, 'stop {#ServiceName}');
    Result := WaitForService(ServiceStopped, 60);
  end;
end;

{ Upgrade: the running server holds its files, so stop it before any file is copied. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not StopServiceAndWait then
    Result := 'The PhotoLibrary service did not stop within 60 seconds. Stop it in the Services app, then run Setup again.';
end;

procedure WriteConfigIfPortChanged;
var
  Lines: String;
begin
  { Only on a first install (no config file yet), and only what is not the default: the server's own
    defaults (appsettings.json) cover everything else, and the setup wizard adds the library folder to this file later. }
  if FileExists(ConfigFile) or ((ChosenPort = '{#DefaultPort}') and (ChosenHttpsPort = '{#DefaultHttpsPort}')) then
    Exit;
  Lines := '';
  if ChosenPort <> '{#DefaultPort}' then
    Lines := '  "Port": ' + ChosenPort;
  if ChosenHttpsPort <> '{#DefaultHttpsPort}' then
  begin
    if Lines <> '' then
      Lines := Lines + ',' + #13#10;
    Lines := Lines + '  "HttpsPort": ' + ChosenHttpsPort;
  end;
  if not SaveStringToFile(ConfigFile, '{' + #13#10 + Lines + #13#10 + '}' + #13#10, False) then
    Problems := Problems + #13#10 + '- write the port into ' + ConfigFile;
end;

procedure InstallService;
var
  Verb: String;
begin
  { Create on a first install, change on an upgrade: the settings are the same. }
  if ServiceExists then
    Verb := 'config'
  else
    Verb := 'create';
  RunStep(Sc, Verb + ' {#ServiceName} binPath= "\"' + AppExe + '\"" start= delayed-auto obj= "{#ServiceAccount}" DisplayName= "{#AppName}"',
    'register the Windows service');
  RunStep(Sc, 'description {#ServiceName} "Backs up photos and videos from your phones. Open http://localhost:' + ChosenPort + '"',
    'set the service description');
  { The virtual account needs the service's own SID (unrestricted) to get the folder rights below. }
  RunStep(Sc, 'sidtype {#ServiceName} unrestricted', 'set the service SID type');
  { Restart 5 s after the first failure (the setup wizard ends the service with exit code 3 and must come back fast),
    60 s after later ones; the count goes back to 0 after an hour without failures. }
  RunStep(Sc, 'failure {#ServiceName} reset= 3600 actions= restart/5000/restart/60000/restart/60000',
    'set the restart-after-failure actions');
  { A stop with an error exit code (not only a crash) counts as a failure, so the actions above run. }
  RunStep(Sc, 'failureflag {#ServiceName} 1', 'set the failure flag');
end;

procedure GrantFolderRights;
begin
  { Modify on the config + start-up log folder (the setup wizard writes config.json; the server writes logs\). }
  RunStep(Icacls, '"' + DataFolder + '" /grant:r "{#ServiceAccount}:(OI)(CI)M"',
    'give the service account Modify rights on ' + DataFolder);
  { Read and run the program files. }
  RunStep(Icacls, '"' + ExpandConstant('{app}') + '" /grant:r "{#ServiceAccount}:(OI)(CI)RX"',
    'give the service account Read rights on the program folder');
end;

{ The second port of the firewall rule, with a comma in front. Empty when encrypted connections are off, and when both ports are the
  same number (the server then runs without them). }
function HttpsPortForRule: String;
begin
  Result := '';
  if (ChosenHttpsPort <> '0') and (ChosenHttpsPort <> ChosenPort) then
    Result := ',' + ChosenHttpsPort;
end;

procedure AddFirewallRule;
begin
  { One rule, replaced on an upgrade (the ports may have changed in the config file). Private networks only. }
  RunTool(Netsh, 'advfirewall firewall delete rule name="{#FirewallRuleName}"');
  RunStep(Netsh, 'advfirewall firewall add rule name="{#FirewallRuleName}" dir=in action=allow protocol=TCP localport=' + ChosenPort + HttpsPortForRule +
    ' profile=private program="' + AppExe + '" enable=yes description="PhotoLibrary server: phones and browsers on your home network (Private networks only)"',
    'add the firewall rule for port ' + ChosenPort + HttpsPortForRule);
  { Phones ask "where is the server?" on UDP 5353 (mDNS). Only from the local subnet, only on Private networks. }
  RunTool(Netsh, 'advfirewall firewall delete rule name="{#DiscoveryRuleName}"');
  RunStep(Netsh, 'advfirewall firewall add rule name="{#DiscoveryRuleName}" dir=in action=allow protocol=UDP localport=5353 remoteip=localsubnet' +
    ' profile=private program="' + AppExe + '" enable=yes description="PhotoLibrary server: phones on your home network find it when its address changed (Private networks, local subnet only)"',
    'add the firewall rule for finding the server');
end;

procedure StartService;
begin
  RunStep(Sc, 'start {#ServiceName}', 'start the service');
  if not WaitForService(ServiceRunning, 60) then
    Problems := Problems + #13#10 + '- the service did not report "running" within 60 seconds';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then
    Exit;
  Problems := '';
  ChosenPort := DecidePort;
  ChosenHttpsPort := DecideHttpsPort;
  Log('Port: ' + ChosenPort + ', port for encrypted connections: ' + ChosenHttpsPort);
  WriteConfigIfPortChanged;
  { An uninstall may have left this for the next restart. The service account is used again now, so its profile stays. }
  RunTool(Schtasks, '/Delete /F /TN "{#ProfileTaskName}"');
  InstallService;
  GrantFolderRights;
  AddFirewallRule;
  StartService;
  if Problems <> '' then
    SuppressibleMsgBox('Setup finished, but some steps did not work:' + Problems + #13#10#13#10 +
      'The setup log in your TEMP folder (Setup Log *.txt) has the details.', mbError, MB_OK, IDOK);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    WizardForm.FinishedLabel.Caption :=
      'PhotoLibrary runs in the background as the Windows service "{#ServiceName}". It starts by itself when Windows starts, ' +
      'also when nobody logs in.' + #13#10#13#10 +
      'Next: open http://localhost:' + ChosenPort + ' to finish the setup. Choose a folder on a data drive for your photos, ' +
      'not in your user folder.' + #13#10#13#10 +
      'Set your Wi-Fi to "Private network" in Windows, so phones at home can connect.';
end;

{ Windows makes a small profile (a folder and a registry entry) for the service account and keeps it when the service is deleted.
  The script removes exactly that one, or lets Windows do it at the next restart. Its words go to the uninstall log. }
procedure RemoveServiceProfile;
var
  Output: TExecOutput;
  Code, I: Integer;
begin
  if not ExecAndCaptureOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\remove-service-profile.ps1') + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code, Output) then
  begin
    Log('The service profile was not removed: PowerShell did not start.');
    Exit;
  end;
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do
    Log('Service profile: ' + Output.StdOut[I]);
  for I := 0 to GetArrayLength(Output.StdErr) - 1 do
    Log('Service profile (error): ' + Output.StdErr[I]);
  Log('Service profile: exit code ' + IntToStr(Code));
end;

{ Uninstall: stop, take back the folder rights (while the account name still resolves), delete the service and the
  firewall rules, remove its profile. The Event Log source goes with its registry key (uninsdeletekey). The library and the config file stay. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  if not StopServiceAndWait then
    Log('The service did not stop within 60 seconds; it is deleted anyway and goes away at the next restart.');
  if ServiceExists then
  begin
    if DirExists(DataFolder) then
      RunTool(Icacls, '"' + DataFolder + '" /remove:g "{#ServiceAccount}"');
    RunTool(Icacls, '"' + ExpandConstant('{app}') + '" /remove:g "{#ServiceAccount}"');
    RunTool(Sc, 'delete {#ServiceName}');
  end;
  RemoveServiceProfile;
  RunTool(Netsh, 'advfirewall firewall delete rule name="{#FirewallRuleName}"');
  RunTool(Netsh, 'advfirewall firewall delete rule name="{#DiscoveryRuleName}"');
end;
