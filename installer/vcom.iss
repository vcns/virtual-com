; SPDX-License-Identifier: MS-PL
; Copyright (c) 2026 VCNS Tech Ltd
;
; The installer, vcom-setup-<version>.exe. build\Build-Installer.ps1 compiles it with Inno Setup 6, defining:
;   Version      the release, e.g. 1.0.3
;   FileVersion  the programs' four-part version, e.g. 1.0.3.31
;   Root         the repository, holding out\publish (Publish-Programs.ps1) and out\Release\package (the driver)
;   Certificate  optional: a test certificate to install and offer to trust
;   Sign         optional: sign the installer and uninstaller with the "vcom" sign tool given to ISCC

#ifndef Version
  #error Define Version, e.g. /DVersion=1.0.3
#endif
#ifndef FileVersion
  #define FileVersion Version
#endif
#ifndef Root
  #define Root ".."
#endif

; The generic edition's names (BridgeEdition.Generic, ServerLocations): the event that asks the bridge to exit, and
; server mode's service and firewall rules.
#define ExitEvent "Local\VcnsVirtualComBridge.Exit"
#define ServiceName "VcnsVirtualComBridgeServer"
#define FirewallRule "VCNS Virtual COM Bridge server"

[Setup]
; Never change AppId: upgrades find the installation by it, and the bridge reads its uninstall entry
; (BridgeEdition.Generic's UpdateSource) to know it may install updates.
AppId={{66E9601D-73D1-478B-AC6E-1163C4E86CF9}
AppName=VCNS Virtual COM
AppVersion={#Version}
AppVerName=VCNS Virtual COM {#Version}
AppPublisher=VCNS Tech Ltd
AppPublisherURL=https://vcns.github.io/virtual-com/
AppSupportURL=https://github.com/vcns/virtual-com/issues
AppUpdatesURL=https://github.com/vcns/virtual-com/releases
AppCopyright=Copyright (c) 2026 VCNS Tech Ltd
VersionInfoVersion={#FileVersion}
VersionInfoDescription=VCNS Virtual COM Setup
DefaultDirName={autopf}\VCNS\virtual-com
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0
OutputDir={#Root}\out\installer
OutputBaseFilename=vcom-setup-{#Version}
SetupIconFile={#Root}\src\vcombridge\Assets\vcombridge.ico
UninstallDisplayIcon={app}\vcombridge.exe
UninstallDisplayName=VCNS Virtual COM
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; The bridge is asked to exit first (PrepareToInstall). Anything still using the files, such as another user's
; bridge, is closed.
CloseApplications=force
RestartApplications=no
#ifdef Sign
SignTool=vcom
#endif

#ifdef Certificate
[Tasks]
Name: trustcert; Description: "Trust the VCNS Virtual COM test certificate on this PC"

[Messages]
SelectTasksLabel2=This release is signed with the project's own test certificate, not yet with a publicly trusted one. Windows installs the virtual COM driver only on PCs that trust it.%n%nTrusting it lets anything signed with that certificate install on this PC, so do it only on PCs you manage. "Remove everything" in the user guide says how to undo it.
#endif

[Files]
Source: "{#Root}\out\publish\vcombridge\vcombridge.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Root}\out\publish\vcomctl\vcomctl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Root}\out\Release\package\vcnsvcom.inf"; DestDir: "{app}\driver"; Flags: ignoreversion
Source: "{#Root}\out\Release\package\vcnsvcom.dll"; DestDir: "{app}\driver"; Flags: ignoreversion
Source: "{#Root}\out\Release\package\vcnsvcom.cat"; DestDir: "{app}\driver"; Flags: ignoreversion
Source: "{#Root}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#Root}\NOTICE"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion
#ifdef Certificate
Source: "{#Certificate}"; DestDir: "{app}"; DestName: "vcom-test-signing.cer"; Flags: ignoreversion
#endif

[Icons]
Name: "{autoprograms}\VCNS Virtual COM Bridge"; Filename: "{app}\vcombridge.exe"

[Run]
; As the user who started Setup, not as administrator. A silent install (an update from the bridge, or a deployment
; tool) starts it only if it was running before.
Filename: "{app}\vcombridge.exe"; Description: "Start VCNS Virtual COM Bridge"; Flags: nowait postinstall runasoriginaluser; Check: ShouldStartBridge

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  RestartRequired = 3010;

var
  BridgeWasRunning: Boolean;
  ServiceWasRunning: Boolean;
  DriverNeedsRestart: Boolean;

function OpenEvent(DesiredAccess: Cardinal; InheritHandle: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

{ Asks the bridge running in this Windows session to exit, as a newer copy taking over does, and waits up to
  15 seconds while it closes its connections. }
procedure CloseRunningBridge;
var
  Event: THandle;
  Waited: Integer;
begin
  Event := OpenEvent(EVENT_MODIFY_STATE, 0, '{#ExitEvent}');
  if Event = 0 then
    Exit;
  BridgeWasRunning := True;
  SetEvent(Event);
  CloseHandle(Event);
  Log('Asked the running bridge to exit.');
  Waited := 0;
  while Waited < 15000 do
  begin
    Sleep(250);
    Waited := Waited + 250;
    Event := OpenEvent(EVENT_MODIFY_STATE, 0, '{#ExitEvent}');
    if Event = 0 then
    begin
      Log('The bridge has exited.');
      Exit;
    end;
    CloseHandle(Event);
  end;
  Log('The bridge is still running after 15 seconds.');
end;

{ Server mode's service runs this installation's bridge, rather than a copy elsewhere. }
function ServiceUsesThisInstallation: Boolean;
var
  ImagePath: String;
begin
  Result := RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\{#ServiceName}', 'ImagePath', ImagePath)
    and (Pos(Lowercase(ExpandConstant('{app}\vcombridge.exe')), Lowercase(ImagePath)) > 0);
end;

function RunHidden(const FileName, Parameters: String): Integer;
begin
  if not Exec(FileName, Parameters, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
  Log(Format('%s %s: exit code %d', [ExtractFileName(FileName), Parameters, Result]));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningBridge;
  if ServiceUsesThisInstallation then
    ServiceWasRunning := RunHidden(ExpandConstant('{sys}\net.exe'), 'stop {#ServiceName}') = 0;
  Result := '';
end;

#ifdef Certificate
procedure TrustCertificate;
var
  Certificate: String;
begin
  Certificate := ExpandConstant('{app}\vcom-test-signing.cer');
  if (RunHidden(ExpandConstant('{sys}\certutil.exe'), '-addstore -f Root "' + Certificate + '"') <> 0)
    or (RunHidden(ExpandConstant('{sys}\certutil.exe'), '-addstore -f TrustedPublisher "' + Certificate + '"') <> 0) then
    SuppressibleMsgBox('Setup couldn''t add the test certificate to this PC''s trusted certificates. '
      + 'To do it yourself, see "Trust the test certificate" in the user guide.', mbError, MB_OK, IDOK);
end;
#endif

{ Puts the driver package in Windows' driver store, which also moves existing ports to this version. If Windows
  doesn't trust its certificate yet, the bridge tries again when it creates a port, and says why if it still can't. }
procedure InstallDriver;
var
  ResultCode: Integer;
begin
  ResultCode := RunHidden(ExpandConstant('{app}\vcomctl.exe'), 'install-driver "' + ExpandConstant('{app}\driver\vcnsvcom.inf') + '"');
  if ResultCode = RestartRequired then
    DriverNeedsRestart := True
  else if ResultCode <> 0 then
    Log('The driver package was not installed; the bridge installs it when it creates a port.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
#ifdef Certificate
    if WizardIsTaskSelected('trustcert') then
      TrustCertificate;
#endif
    InstallDriver;
    if ServiceWasRunning then
      RunHidden(ExpandConstant('{sys}\net.exe'), 'start {#ServiceName}');
  end;
end;

function NeedRestart: Boolean;
begin
  Result := DriverNeedsRestart;
end;

function ShouldStartBridge: Boolean;
begin
  Result := (not WizardSilent) or BridgeWasRunning;
end;

function InitializeUninstall: Boolean;
begin
  CloseRunningBridge;
  Result := True;
end;

{ The service and firewall rules would point at a program that's gone. Virtual ports, the driver, a trusted test
  certificate and settings stay: "Remove everything" in the user guide removes them. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and ServiceUsesThisInstallation then
  begin
    RunHidden(ExpandConstant('{sys}\net.exe'), 'stop {#ServiceName}');
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'delete {#ServiceName}');
  end;
  if CurUninstallStep = usUninstall then
    RunHidden(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="{#FirewallRule}" program="'
      + ExpandConstant('{app}\vcombridge.exe') + '"');
end;
