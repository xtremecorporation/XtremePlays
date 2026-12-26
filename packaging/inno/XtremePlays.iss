; X-TREME PLAY'S — classic professional Windows installer (Inno Setup 6)
; ---------------------------------------------------------------------
; Architecture (do not change without reading docs/UPDATING.md):
;   Inno Setup is the classic front-end wizard (welcome, agreement,
;   components, shortcuts, location, progress, finish). The actual app
;   payload is the Velopack Setup.exe, run silently with --installto
;   pointing at the folder chosen in this wizard. Velopack therefore
;   lays down its standard layout (Update.exe, current\, launcher stub)
;   and in-app auto-updates keep working exactly as before. Inno adds
;   the VB-CABLE component, WebView2 runtime check, shortcut choices
;   and the registered uninstaller with options.
;   Uninstall runs Velopack's "Update.exe uninstall --silent" (which
;   removes app files/shortcuts and fires the app's goodbye hook), then
;   applies the user's tick choices, then opens the thank-you page.
;
; Build: packaging/build-inno-installer.ps1 passes the defines below.
;   /DAppVersion=3.0.5
;   /DVelopackSetupPath=<path to XtremePlays-win-Setup.exe>
;   /DDriverPackagePath=<path to VBCABLE_Driver_Pack45.zip>
;   /DOutputDir=<folder for the finished Full Setup exe>

#ifndef AppVersion
  #define AppVersion "3.0.5"
#endif
#ifndef VelopackSetupPath
  #error VelopackSetupPath define is required (see build-inno-installer.ps1)
#endif
#ifndef DriverPackagePath
  #error DriverPackagePath define is required (see build-inno-installer.ps1)
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts"
#endif

#define AppName "X-TREME PLAY'S"
#define AppPublisher "X-TREME CORPORATION"
#define AppUrl "https://xtcorp.pro.bd/products/x-treme-plays"
#define UninstallUrl "https://xtcorp.pro.bd/products/x-treme-plays/uninstall"
#define AppExeName "X-TREME PLAY'S.exe"
#define VbAudioThumbprint "A77952D93229D0EC36E2543081EEA7D125732B9C"

[Setup]
; NOTE: AppId must never change, or upgrades/uninstall registration break.
AppId={{7E4B1C2A-9D3F-4A6E-B5C1-2F8A0D6E4B91}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
AppUpdatesURL={#AppUrl}
AppCopyright=Copyright (c) 2026 {#AppPublisher}
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}.0
; Per-user install (Velopack updates without administrator rights).
; The VB-CABLE driver step asks Windows for permission by itself.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\XtremePlays
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=agreement.txt
WizardStyle=modern
WizardSizePercent=110
WizardImageFile=wizard-164x314.bmp,wizard-246x471.bmp,wizard-328x628.bmp
WizardSmallImageFile=wizard-small-55.bmp,wizard-small-83.bmp,wizard-small-110.bmp
SetupIconFile=..\..\src\XtremePlays.App\Assets\XtremePlays.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename=XtremePlays-{#AppVersion}-Full-Setup
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes
RestartApplications=no
; The app folder is managed by Velopack; never let Inno delete user
; data folders on upgrade. Uninstall options handle data explicitly.
UsePreviousAppDir=yes
UsePreviousTasks=yes
UsePreviousGroup=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Types]
Name: "full"; Description: "Full installation (recommended)"
Name: "custom"; Description: "Custom installation"; Flags: iscustom

[Components]
Name: "main"; Description: "{#AppName} (required)"; Types: full custom; Flags: fixed
Name: "vbcable"; Description: "VB-CABLE virtual audio driver (for audio sharing to Discord etc.)"; Types: full

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Components: main
Name: "startmenuicon"; Description: "Create a &Start Menu shortcut"; GroupDescription: "Shortcuts:"; Components: main

[Files]
; Velopack payload: extracted to temp, run silently in [Code].
Source: "{#VelopackSetupPath}"; DestDir: "{tmp}"; DestName: "XtremePlays-Velopack-Setup.exe"; Flags: deleteafterinstall ignoreversion; Components: main
; VB-CABLE official package, unchanged (donationware; see agreement).
Source: "{#DriverPackagePath}"; DestDir: "{tmp}"; DestName: "VBCABLE_Driver_Pack45.zip"; Flags: deleteafterinstall ignoreversion; Components: vbcable
; License/credit records beside the launcher (survive Velopack updates,
; which only replace the current\ folder).
Source: "agreement.txt"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion; Components: main
Source: "..\..\NOTICE.md"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion; Components: main
Source: "..\third-party\VB-CABLE-NOTICE.txt"; DestDir: "{app}\ThirdParty"; Flags: ignoreversion; Components: main

[Icons]
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Tasks: startmenuicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent unchecked

[UninstallDelete]
; Inno's own copies next to the Velopack layout.
Type: files; Name: "{app}\LICENSE.txt"
Type: files; Name: "{app}\NOTICE.txt"
Type: dirifempty; Name: "{app}\ThirdParty"
Type: dirifempty; Name: "{app}"

[Code]
const
  DriverServiceKey = 'SYSTEM\CurrentControlSet\Services\VBAudioVACMME';
  WebViewRuntimeKey = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  VelopackUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays';
  LegacyUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays';

var
  RemoveSettings: Boolean;
  RemoveDownloads: Boolean;
  RemoveDriver: Boolean;

{ ---------- helpers ---------- }

function DriverInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, DriverServiceKey);
end;

function WebViewRuntimeInstalled: Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM32, WebViewRuntimeKey, 'pv', Version) and
     (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, WebViewRuntimeKey, 'pv', Version) and
     (Version <> '') and (Version <> '0.0.0.0'));
end;

procedure SetStatus(const Text: String);
begin
  if not WizardSilent then
  begin
    WizardForm.StatusLabel.Caption := Text;
    WizardForm.StatusLabel.Update;
  end;
  Log(Text);
end;

function RunAndWait(const Filename, Params, WorkingDir: String;
  var ResultCode: Integer): Boolean;
begin
  Result := Exec(Filename, Params, WorkingDir, SW_HIDE,
    ewWaitUntilTerminated, ResultCode);
end;

{ Runs a PowerShell command hidden; returns its exit code, or -1. }
function RunPowerShell(const Command: String): Integer;
var
  ResultCode: Integer;
begin
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
       '-NoProfile -ExecutionPolicy Bypass -Command "' + Command + '"',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode
  else
    Result := -1;
end;

{ ---------- install steps ---------- }

procedure InstallWebViewRuntimeIfNeeded;
var
  Bootstrapper: String;
  ResultCode: Integer;
begin
  if WebViewRuntimeInstalled then
    Exit;
  SetStatus('Installing Microsoft WebView2 Runtime (internet required)...');
  Bootstrapper := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
  try
    DownloadTemporaryFile(
      'https://go.microsoft.com/fwlink/p/?LinkId=2124703',
      'MicrosoftEdgeWebview2Setup.exe', '', nil);
  except
    RaiseException('Could not download the Microsoft WebView2 Runtime, ' +
      'which X-TREME PLAY''S needs to run. Check your internet ' +
      'connection and run setup again.');
  end;
  { Only run a bootstrapper signed by Microsoft. }
  if RunPowerShell(
       '$s = Get-AuthenticodeSignature ''' + Bootstrapper + '''; ' +
       'if ($s.Status -ne ''Valid'' -or ' +
       '$s.SignerCertificate.Subject -notmatch ''Microsoft'') { exit 3 }') <> 0 then
    RaiseException('Windows could not verify the WebView2 Runtime ' +
      'installer signature. Setup was stopped for your safety.');
  if (not RunAndWait(Bootstrapper, '/silent /install',
        ExpandConstant('{tmp}'), ResultCode)) or
     (not WebViewRuntimeInstalled) then
    RaiseException('The Microsoft WebView2 Runtime could not be ' +
      'installed. Run setup again, or install WebView2 Runtime from ' +
      'microsoft.com and retry.');
end;

procedure InstallAppPayload;
var
  ResultCode: Integer;
  Launcher: String;
begin
  SetStatus('Installing X-TREME PLAY''S...');
  if not RunAndWait(ExpandConstant('{tmp}\XtremePlays-Velopack-Setup.exe'),
       '--silent --installto "' + ExpandConstant('{app}') + '"',
       ExpandConstant('{tmp}'), ResultCode) then
    RaiseException('Could not launch the app installer.');
  if ResultCode <> 0 then
    RaiseException('The app installer exited with code ' +
      IntToStr(ResultCode) + '. Close X-TREME PLAY''S if it is ' +
      'running, then run setup again.');
  Launcher := ExpandConstant('{app}\X-TREME PLAY''S.exe');
  if not FileExists(Launcher) then
    RaiseException('Setup finished but the app launcher was not found ' +
      'at ' + Launcher + '. Run setup again.');
  { Velopack registers its own uninstall entry; this wizard's entry
    (with options) is the one users should see, so remove Velopack's.
    The app re-checks this on startup after auto-updates. }
  RegDeleteKeyIncludingSubkeys(HKCU, VelopackUninstallKey);
  { Velopack always creates both shortcuts; honour the tick choices. }
  if not WizardIsTaskSelected('desktopicon') then
    DeleteFile(ExpandConstant('{userdesktop}\X-TREME PLAY''S.lnk'));
  if not WizardIsTaskSelected('startmenuicon') then
    DeleteFile(ExpandConstant('{userprograms}\X-TREME PLAY''S.lnk'));
end;

procedure InstallDriverIfSelected;
var
  ExtractDir, DriverSetup: String;
  ResultCode: Integer;
begin
  if not WizardIsComponentSelected('vbcable') then
    Exit;
  if DriverInstalled then
  begin
    SetStatus('VB-CABLE driver is already installed.');
    Exit;
  end;
  SetStatus('Installing VB-CABLE audio driver. Windows will ask for ' +
    'permission; you can decline and still use the app...');
  ExtractDir := ExpandConstant('{tmp}\vbcable-package');
  if RunPowerShell(
       'Expand-Archive -LiteralPath ''' +
       ExpandConstant('{tmp}\VBCABLE_Driver_Pack45.zip') +
       ''' -DestinationPath ''' + ExtractDir + ''' -Force') <> 0 then
  begin
    SuppressibleMsgBox('The VB-CABLE package could not be opened. ' +
      'The app is installed; run Full Setup again to retry the driver.',
      mbError, MB_OK, IDOK);
    Exit;
  end;
  DriverSetup := ExtractDir + '\VBCABLE_Setup_x64.exe';
  if not FileExists(DriverSetup) then
  begin
    SuppressibleMsgBox('The bundled 64-bit VB-CABLE installer was not ' +
      'found. The app is installed; run Full Setup again to retry.',
      mbError, MB_OK, IDOK);
    Exit;
  end;
  { Only run the driver installer signed by VB-Audio (pinned thumbprint,
    same check the previous setup performed). }
  if RunPowerShell(
       '$s = Get-AuthenticodeSignature ''' + DriverSetup + '''; ' +
       'if ($s.Status -ne ''Valid'' -or ' +
       '$s.SignerCertificate.Thumbprint -ne ''{#VbAudioThumbprint}'') ' +
       '{ exit 3 }') <> 0 then
  begin
    SuppressibleMsgBox('Windows could not verify the VB-Audio signature ' +
      'of the driver installer, so it was not launched. The app is ' +
      'installed without the driver.',
      mbError, MB_OK, IDOK);
    Exit;
  end;
  { The VB-Audio setup shows its own window and requests elevation. }
  if not Exec(DriverSetup, '', ExtractDir, SW_SHOW,
       ewWaitUntilTerminated, ResultCode) then
  begin
    SuppressibleMsgBox('Could not launch the VB-CABLE setup. The app ' +
      'is installed; run Full Setup again to retry the driver.',
      mbError, MB_OK, IDOK);
    Exit;
  end;
  if not DriverInstalled then
    SuppressibleMsgBox('VB-CABLE is not ready yet. If Windows asked ' +
      'for a restart, restart and it should appear; otherwise run ' +
      'Full Setup again. The app itself is installed and ready.',
      mbInformation, MB_OK, IDOK);
end;

procedure RemoveLegacyMachineInstallIfPresent;
var
  LegacyDir: String;
begin
  LegacyDir := ExpandConstant('{commonpf}\X-TREME PLAY''S');
  if (not DirExists(LegacyDir)) and
     (not RegKeyExists(HKLM, LegacyUninstallKey)) then
    Exit;
  if SuppressibleMsgBox('An old system-wide installation of ' +
       'X-TREME PLAY''S was found. Setup will remove it (your settings ' +
       'and downloads are kept) and install the current version for ' +
       'your user account. Windows will ask for permission.',
       mbConfirmation, MB_OKCANCEL, IDOK) <> IDOK then
    Exit;
  { Elevated cleanup of the pre-Velopack machine install. }
  RunPowerShell(
    'Start-Process powershell -Verb RunAs -Wait -ArgumentList ' +
    '''-NoProfile -ExecutionPolicy Bypass -Command ' +
    '"Remove-Item -LiteralPath ''''' + LegacyDir +
    ''''' -Recurse -Force -ErrorAction SilentlyContinue; ' +
    'Remove-Item -LiteralPath ''' +
    '''HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays''' +
    ' -Recurse -Force -ErrorAction SilentlyContinue"''');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RemoveLegacyMachineInstallIfPresent;
    InstallWebViewRuntimeIfNeeded;
    InstallAppPayload;
    InstallDriverIfSelected;
    SetStatus('Setup complete. The app will check for updates automatically.');
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Dir := Lowercase(WizardForm.DirEdit.Text);
    { Velopack updates run as the signed-in user, so the folder must be
      writable without administrator rights. }
    if (Pos(Lowercase(ExpandConstant('{commonpf}')), Dir) = 1) or
       (Pos(Lowercase(ExpandConstant('{win}')), Dir) = 1) then
    begin
      SuppressibleMsgBox('Please choose a folder inside your user ' +
        'account (the default is recommended). X-TREME PLAY''S ' +
        'updates itself automatically, which needs a folder Windows ' +
        'lets your account write to without administrator permission.',
        mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

procedure InitializeWizard;
begin
  if DriverInstalled then
    Log('VB-CABLE driver already present; driver step will be skipped.');
end;

{ ---------- uninstall ---------- }

function InitializeUninstall: Boolean;
var
  Form: TSetupForm;
  IntroLabel: TNewStaticText;
  SettingsCheck, DownloadsCheck, DriverCheck: TNewCheckBox;
  UninstallButton, CancelButton: TButton;
begin
  RemoveSettings := False;
  RemoveDownloads := False;
  RemoveDriver := False;
  Result := True;
  if UninstallSilent then
    Exit;
  { Classic uninstall options dialog. Everything starts unticked:
    user data and the shared driver stay unless explicitly chosen. }
  Form := CreateCustomForm;
  try
    Form.ClientWidth := ScaleX(430);
    Form.ClientHeight := ScaleY(238);
    Form.Caption := 'Uninstall X-TREME PLAY''S';
    Form.BorderStyle := bsDialog;
    Form.BorderIcons := [biSystemMenu];
    Form.Center;

    IntroLabel := TNewStaticText.Create(Form);
    IntroLabel.Parent := Form;
    IntroLabel.Left := ScaleX(16);
    IntroLabel.Top := ScaleY(14);
    IntroLabel.Width := ScaleX(398);
    IntroLabel.Height := ScaleY(42);
    IntroLabel.AutoSize := False;
    IntroLabel.WordWrap := True;
    IntroLabel.Caption := 'X-TREME PLAY''S itself will be removed. ' +
      'Optionally, also remove the items you tick below. Anything ' +
      'left unticked stays on this PC, so reinstalling later picks ' +
      'up where you left off.';

    SettingsCheck := TNewCheckBox.Create(Form);
    SettingsCheck.Parent := Form;
    SettingsCheck.Left := ScaleX(24);
    SettingsCheck.Top := ScaleY(66);
    SettingsCheck.Width := ScaleX(390);
    SettingsCheck.Caption :=
      'My settings, bookmarks, plugins and soundboard';
    SettingsCheck.Checked := False;

    DownloadsCheck := TNewCheckBox.Create(Form);
    DownloadsCheck.Parent := Form;
    DownloadsCheck.Left := ScaleX(24);
    DownloadsCheck.Top := ScaleY(94);
    DownloadsCheck.Width := ScaleX(390);
    DownloadsCheck.Caption :=
      'My downloaded music (deletes the files permanently)';
    DownloadsCheck.Checked := False;

    DriverCheck := TNewCheckBox.Create(Form);
    DriverCheck.Parent := Form;
    DriverCheck.Left := ScaleX(24);
    DriverCheck.Top := ScaleY(122);
    DriverCheck.Width := ScaleX(390);
    DriverCheck.Caption :=
      'VB-CABLE audio driver (shared with other apps)';
    DriverCheck.Checked := False;
    DriverCheck.Enabled := DriverInstalled;

    UninstallButton := TButton.Create(Form);
    UninstallButton.Parent := Form;
    UninstallButton.Left := ScaleX(238);
    UninstallButton.Top := ScaleY(192);
    UninstallButton.Width := ScaleX(88);
    UninstallButton.Height := ScaleY(28);
    UninstallButton.Caption := 'Uninstall';
    UninstallButton.ModalResult := mrOk;
    UninstallButton.Default := True;

    CancelButton := TButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Left := ScaleX(334);
    CancelButton.Top := ScaleY(192);
    CancelButton.Width := ScaleX(80);
    CancelButton.Height := ScaleY(28);
    CancelButton.Caption := 'Cancel';
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;

    Result := Form.ShowModal = mrOk;
    if Result then
    begin
      RemoveSettings := SettingsCheck.Checked;
      RemoveDownloads := DownloadsCheck.Checked;
      RemoveDriver := DriverCheck.Checked;
    end;
  finally
    Form.Free;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  DataDir: String;
  ErrorCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Velopack removes the app files/shortcuts and fires the app's
      goodbye hook. Wait for it before applying the tick choices. }
    if FileExists(ExpandConstant('{app}\Update.exe')) then
      Exec(ExpandConstant('{app}\Update.exe'), 'uninstall --silent',
        ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated,
        ResultCode);
    DeleteFile(ExpandConstant('{userdesktop}\X-TREME PLAY''S.lnk'));
    DeleteFile(ExpandConstant('{userprograms}\X-TREME PLAY''S.lnk'));
    RegDeleteKeyIncludingSubkeys(HKCU, VelopackUninstallKey);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\XtremeCorporation\XtremePlays');
    if RemoveDownloads then
      DelTree(DataDir + '\Downloads', True, True, True);
    if RemoveSettings then
    begin
      { Settings/plugins/soundboard go; downloads only if ticked above. }
      DelTree(DataDir + '\Plugins', True, True, True);
      DelTree(DataDir + '\Sfx', True, True, True);
      DelTree(DataDir + '\BrowserData', True, True, True);
      DelTree(DataDir + '\AdBlockLists', True, True, True);
      DeleteFile(DataDir + '\settings.json');
      DeleteFile(DataDir + '\sfx-library.json');
      DeleteFile(DataDir + '\downloads-library.json');
      DeleteFile(DataDir + '\services-cache.json');
      DeleteFile(DataDir + '\crash.log');
      DeleteFile(DataDir + '\steps.log');
      RemoveDir(DataDir);
      RemoveDir(ExpandConstant('{localappdata}\XtremeCorporation'));
    end;
    if RemoveDriver and DriverInstalled then
    begin
      { VB-Audio's own uninstaller, elevated. Best effort only: the
        driver is shared, and a decline must not fail the uninstall. }
      RunPowerShell(
        '$u = Get-ChildItem ''$env:ProgramFiles\VB\CABLE'' ' +
        '-Filter ''VBCABLE_Setup*.exe'' -ErrorAction SilentlyContinue | ' +
        'Select-Object -First 1; ' +
        'if ($u) { Start-Process $u.FullName -Verb RunAs -Wait }');
    end;
    { Thank-you page, non-blocking. The app's Velopack goodbye hook
      opens the same page; opening it here too covers uninstalls where
      the hook cannot run. Silent uninstalls never open a browser. }
    if not UninstallSilent then
      ShellExec('open', '{#UninstallUrl}', '', '', SW_SHOW, ewNoWait,
        ErrorCode);
  end;
end;
