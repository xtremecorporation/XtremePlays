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
;
;   ORDER IS CRITICAL (3.0.6 bug): Velopack Setup replaces the whole
;   target folder -- over a non-empty folder it renames the folder
;   aside and deletes it on success. The payload therefore runs at
;   ssInstall, BEFORE Inno writes any file, shortcut, registry entry
;   or unins000.exe/unins000.dat into {app}. Running it at
;   ssPostInstall (the old code) deleted Inno's own uninstaller and
;   LICENSE/NOTICE copies, leaving a Control Panel entry pointing at
;   a missing unins000.exe -- and the old code then deleted Velopack's
;   working entry too, so nothing could uninstall the app.
;   Velopack's registry entry is only removed at ssPostInstall, after
;   Inno's uninstaller files and registry entry are verified present.
;
;   Uninstall removes the Velopack layout (current\, packages\,
;   Update.exe, launcher stub) directly instead of running
;   "Update.exe uninstall --silent": Velopack would delete the whole
;   {app} folder including this uninstaller, and its goodbye hook
;   would open the thank-you page even for silent uninstalls (and a
;   second time next to the page opened here). Inno then applies the
;   user's tick choices and opens the thank-you page once,
;   non-silent only. User data in
;   %LOCALAPPDATA%\XtremeCorporation\XtremePlays is outside {app}
;   and is preserved unless the user ticks its removal.
;
; Build: packaging/build-inno-installer.ps1 passes the defines below.
;   /DAppVersion=3.0.7
;   /DVelopackSetupPath=<path to XtremePlays-win-Setup.exe>
;   /DDriverPackagePath=<path to VBCABLE_Driver_Pack45.zip>
;   /DOutputDir=<folder for the finished Full Setup exe>

#ifndef AppVersion
  #define AppVersion "3.0.7"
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
#define VbAudioThumbprint "A77952D93229D0EC36E2543081EEA7D125732B9C3229D0EC36E2543081EEA7D125732B9C"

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
; Explicit (these are also the defaults): the uninstaller must exist,
; live in {app} beside the launcher, and be the registered Control
; Panel / Settings entry. With PrivilegesRequired=lowest that entry
; is HKCU\...\Uninstall\{AppId}_is1 -- a different key from
; Velopack's HKCU\...\Uninstall\XtremePlays.
Uninstallable=yes
CreateUninstallRegKey=yes
UninstallFilesDir={app}
SetupLogging=yes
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
; Velopack payload: dontcopy + ExtractTemporaryFile in [Code] at
; ssInstall, before Inno writes anything into {app} (see header).
; Listed first so solid compression can extract it without first
; decompressing the driver package.
Source: "{#VelopackSetupPath}"; DestDir: "{tmp}"; DestName: "XtremePlays-Velopack-Setup.exe"; Flags: dontcopy ignoreversion; Components: main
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
Type: files; Name: "{app}\ThirdParty\*"
Type: dirifempty; Name: "{app}\ThirdParty"
; The Velopack layout itself (targeted names only -- never a
; wildcard over {app}, and never the user-data folder, which lives
; outside {app} and is handled by the uninstall tick choices).
Type: filesandordirs; Name: "{app}\current"
Type: filesandordirs; Name: "{app}\packages"
Type: files; Name: "{app}\Update.exe"
Type: files; Name: "{app}\{#AppExeName}"
Type: files; Name: "{app}\sq.version"
Type: dirifempty; Name: "{app}"

[Code]
const
  DriverServiceKey = 'SYSTEM\CurrentControlSet\Services\VBAudioVACMME';
  WebViewRuntimeKey = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  VelopackUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays';
  { Inno's own entry: AppId (above) plus the "_is1" suffix Inno
    appends. Keep in sync with AppId; never change either. }
  InnoUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E4B1C2A-9D3F-4A6E-B5C1-2F8A0D6E4B91}_is1';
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

{ True when Dir exists and holds anything besides '.'/'..'. }
function DirHasEntries(const Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Dir) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;


{ Closes this app's own processes running from Dir (install folder),
  so its files are not locked during install/uninstall. Only
  processes whose executable path is inside Dir are stopped; user
  data lives elsewhere and is never touched. }
procedure CloseAppProcesses(const Dir: String);
var
  Root: String;
begin
  Root := AddBackslash(Dir);
  StringChangeEx(Root, '''', '''''', True);
  RunPowerShell(
    '$root = ''' + Root + '''; ' +
    'Get-Process -Name ''XtremePlays'' -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -and $_.Path.StartsWith($root, ' +
    '[System.StringComparison]::OrdinalIgnoreCase) } | ' +
    'Stop-Process -Force -ErrorAction SilentlyContinue; ' +
    'Start-Sleep -Milliseconds 500');
end;

{ A folder Velopack may replace wholesale: a previous install of
  this app (Velopack layout, Inno uninstaller, or just the license
  copies an earlier uninstall left behind). Anything else non-empty
  is refused, because Velopack Setup deletes the whole target
  folder's previous contents (see header). }
function IsReplaceableInstallDir(const Dir: String): Boolean;
begin
  Result :=
    (FileExists(AddBackslash(Dir) + 'Update.exe') and
     DirExists(AddBackslash(Dir) + 'current')) or
    FileExists(AddBackslash(Dir) + 'current\XtremePlays.exe') or
    FileExists(AddBackslash(Dir) + 'current\XtremePlays.dll') or
    FileExists(AddBackslash(Dir) + 'X-TREME PLAY''S.exe') or
    FileExists(AddBackslash(Dir) + 'unins000.exe') or
    (DirExists(AddBackslash(Dir) + 'packages') and
     FileExists(AddBackslash(Dir) + 'sq.version')) or
    (FileExists(AddBackslash(Dir) + 'LICENSE.txt') and
     FileExists(AddBackslash(Dir) + 'NOTICE.txt'));
end;

{ '' when Dir is a safe install target, else the reason it is not.
  Checked on the directory page and again at ssInstall, so silent
  installs (/DIR=...) cannot bypass it. }
function InstallDirProblem(const Dir: String): String;
var
  Clean, Lower: String;
begin
  Result := '';
  Clean := RemoveBackslashUnlessRoot(Trim(Dir));
  Lower := Lowercase(Clean);
  if (Clean = '') or (Length(Clean) <= 3) then
  begin
    Result := 'Please choose a folder for X-TREME PLAY''S ' +
      '(the default is recommended), not a drive root.';
  end
  else if (Pos(Lowercase(ExpandConstant('{commonpf}')), Lower) = 1) or
          (Pos(Lowercase(ExpandConstant('{win}')), Lower) = 1) or
          (Lower = Lowercase(ExpandConstant('{localappdata}'))) or
          (Lower = Lowercase(ExpandConstant('{userappdata}'))) or
          (Lower = Lowercase(ExpandConstant('{%USERPROFILE}'))) then
  begin
    Result := 'Please choose a dedicated folder inside your user ' +
      'account (the default is recommended). X-TREME PLAY''S ' +
      'updates itself automatically, which needs a folder Windows ' +
      'lets your account write to without administrator permission.';
  end
  else if DirExists(Clean) and DirHasEntries(Clean) and
          (not IsReplaceableInstallDir(Clean)) then
  begin
    Result := 'The folder "' + Clean + '" already contains other ' +
      'files. Please choose a new or empty folder for ' +
      'X-TREME PLAY''S (the default is recommended), so setup ' +
      'cannot disturb anything else in that folder.';
  end;
end;

{ True only when Inno's uninstaller files are on disk in (app) AND
  Inno's Control Panel entry exists. Velopack's entry must never be
  removed before this holds, or no working uninstaller remains. }
function InnoUninstallerReady: Boolean;
var
  UninstallExe: String;
begin
  UninstallExe := ExpandConstant('{uninstallexe}');
  Result := FileExists(UninstallExe) and
    FileExists(ChangeFileExt(UninstallExe, '.dat')) and
    RegKeyExists(HKCU, InnoUninstallKey);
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

{ Runs at ssInstall, before Inno writes files/shortcuts/registry/
  unins000.* into (app): Velopack Setup replaces the whole target
  folder, so anything Inno wrote there first would be deleted
  (the 3.0.6 bug -- see header). }
procedure InstallAppPayload;
var
  ResultCode: Integer;
  Launcher: String;
begin
  SetStatus('Installing X-TREME PLAY''S...');
  CloseAppProcesses(ExpandConstant('{app}'));
  ExtractTemporaryFile('XtremePlays-Velopack-Setup.exe');
  if not RunAndWait(ExpandConstant('{tmp}\XtremePlays-Velopack-Setup.exe'),
       '--silent --installto "' + ExpandConstant('{app}') + '"',
       ExpandConstant('{tmp}'), ResultCode) then
    RaiseException('Could not launch the app installer.');
  if ResultCode <> 0 then
    RaiseException('The app installer exited with code ' +
      IntToStr(ResultCode) + '. Close X-TREME PLAY''S if it is ' +
      'running, then run setup again.');
  Launcher := ExpandConstant('{app}') + '\X-TREME PLAY''S.exe';
  if (not FileExists(Launcher)) or
     (not FileExists(ExpandConstant('{app}\Update.exe'))) or
     (not DirExists(ExpandConstant('{app}\current'))) then
    RaiseException('Setup finished but the app was not found at ' +
      ExpandConstant('{app}') + '. Run setup again.');
  { Velopack's own uninstall entry is deliberately left in place
    here: Inno's entry does not exist yet at ssInstall. It is
    removed at ssPostInstall once Inno's uninstaller is verified
    (VerifyUninstallerRegistered), so a failed install can never
    leave the app with no working uninstaller. }
  { Velopack always creates both shortcuts; honour the tick choices.
    Inno's [Icons] entries, created after ssInstall, re-create the
    ticked ones pointing at the same launcher. }
  if not WizardIsTaskSelected('desktopicon') then
    DeleteFile(ExpandConstant('{userdesktop}\X-TREME PLAY''S.lnk'));
  if not WizardIsTaskSelected('startmenuicon') then
    DeleteFile(ExpandConstant('{userprograms}\X-TREME PLAY''S.lnk'));
end;

{ Runs at ssPostInstall, after Inno has written its files, icons,
  registry entry and unins000.exe/.dat into (app). Fails the whole
  setup (leaving Velopack's entry as the working uninstaller) if
  Inno's uninstaller is not verifiably registered; only then is
  Velopack's duplicate entry removed. The app re-checks this on
  startup after auto-updates, with the same guard. }
procedure VerifyUninstallerRegistered;
begin
  if not InnoUninstallerReady then
    RaiseException('Setup could not register the uninstaller in ' +
      ExpandConstant('{app}') + '. The app is installed and can ' +
      'still be removed from Windows Settings; run Full Setup ' +
      'again to repair the uninstaller.');
  RegDeleteKeyIncludingSubkeys(HKCU, VelopackUninstallKey);
  Log('Inno uninstaller verified at ' +
    ExpandConstant('{uninstallexe}') +
    '; Velopack duplicate entry removed.');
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
       '$s.SignerCertificate.Thumbprint -ne ''A77952D93229D0EC36E2543081EEA7D125732B9C'') ' +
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
var
  Problem: String;
begin
  if CurStep = ssInstall then
  begin
    { Before Inno writes anything into (app) (see header): validate
      the target (silent installs skip the directory page), then
      let Velopack replace the folder. Inno's files, icons,
      registry entry and unins000.* are written afterwards and
      therefore survive. }
    Problem := InstallDirProblem(ExpandConstant('{app}'));
    if Problem <> '' then
      RaiseException(Problem);
    RemoveLegacyMachineInstallIfPresent;
    InstallWebViewRuntimeIfNeeded;
    InstallAppPayload;
  end
  else if CurStep = ssPostInstall then
  begin
    InstallDriverIfSelected;
    VerifyUninstallerRegistered;
    SetStatus('Setup complete. The app will check for updates automatically.');
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Problem := InstallDirProblem(WizardForm.DirEdit.Text);
    if Problem <> '' then
    begin
      SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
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
  UninstallButton, CancelButton: TNewButton;
begin
  RemoveSettings := False;
  RemoveDownloads := False;
  RemoveDriver := False;
  Result := True;
  if UninstallSilent then
    Exit;
  { Classic uninstall options dialog. Everything starts unticked:
    user data and the shared driver stay unless explicitly chosen. }
#if Ver >= EncodeVer(6,6,0)
  { Inno Setup 6.6+: size is given upfront (ClientWidth/Height are
    read-only) and must not be pre-scaled. }
  Form := CreateCustomForm(430, 238, False, False);
#else
  Form := CreateCustomForm;
  Form.ClientWidth := ScaleX(430);
  Form.ClientHeight := ScaleY(238);
#endif
  try
    Form.Caption := 'Uninstall X-TREME PLAY''S';
    Form.BorderStyle := bsDialog;
    Form.BorderIcons := [biSystemMenu];
    Form.Position := poScreenCenter;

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

    UninstallButton := TNewButton.Create(Form);
    UninstallButton.Parent := Form;
    UninstallButton.Left := ScaleX(238);
    UninstallButton.Top := ScaleY(192);
    UninstallButton.Width := ScaleX(88);
    UninstallButton.Height := ScaleY(28);
    UninstallButton.Caption := 'Uninstall';
    UninstallButton.ModalResult := mrOk;
    UninstallButton.Default := True;

    CancelButton := TNewButton.Create(Form);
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
  DataDir: String;
  ErrorCode: Integer;
  Attempt: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    { A running app locks its own files and would leave the whole
      current folder behind; close only this install's processes. }
    CloseAppProcesses(ExpandConstant('{app}'));
    { Shortcuts and Velopack's registry entry go now; Inno then
      removes its logged files/icons/entry plus the Velopack layout
      listed in [UninstallDelete]. "Update.exe uninstall" is
      deliberately NOT run: Velopack deletes the whole (app) folder
      (including this uninstaller) and its goodbye hook would open
      the thank-you page even for silent uninstalls. The hook only
      opens that page, which is opened once below instead. }
    DeleteFile(ExpandConstant('{userdesktop}\X-TREME PLAY''S.lnk'));
    DeleteFile(ExpandConstant('{userprograms}\X-TREME PLAY''S.lnk'));
    RegDeleteKeyIncludingSubkeys(HKCU, VelopackUninstallKey);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    { Belt and braces for anything [UninstallDelete] could not
      remove (e.g. a file was briefly locked): the Velopack layout
      by exact name, then (app) itself only if now empty. User
      data is outside (app) and untouched unless ticked below. }
    for Attempt := 1 to 6 do
    begin
      DelTree(ExpandConstant('{app}\current'), True, True, True);
      DelTree(ExpandConstant('{app}\packages'), True, True, True);
      DeleteFile(ExpandConstant('{app}\Update.exe'));
      DeleteFile(ExpandConstant('{app}') + '\X-TREME PLAY''S.exe');
      DeleteFile(ExpandConstant('{app}\sq.version'));
      DeleteFile(ExpandConstant('{app}\LICENSE.txt'));
      DeleteFile(ExpandConstant('{app}\NOTICE.txt'));
      DelTree(ExpandConstant('{app}\ThirdParty'), True, True, True);
      if (not DirExists(ExpandConstant('{app}\current'))) and
         (not DirExists(ExpandConstant('{app}\packages'))) then
        Break;
      Sleep(500);
    end;
    RemoveDir(ExpandConstant('{app}'));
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
    { Thank-you page, once, non-blocking. Silent uninstalls never
      open a browser. (Velopack-only uninstalls, without this
      wizard, open the same page from the app's goodbye hook.) }
    if not UninstallSilent then
      ShellExec('open', 'https://xtcorp.pro.bd/products/x-treme-plays/uninstall', '', '', SW_SHOW, ewNoWait,
        ErrorCode);
  end;
end;
