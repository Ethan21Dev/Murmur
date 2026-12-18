; Murmur's installer (Inno Setup 6.3 or later).
;
; One Setup.exe, installed for the current user only: no administrator rights,
; no certificate to trust. It installs Murmur, checks for GenieX, and offers to
; download the speech model with GenieX's own `geniex pull`.
;
; Build: installer\Build-Installer.ps1 (publishes Murmur, then runs ISCC on this file),
; or the "Installer" GitHub Actions workflow.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "Murmur"
#define AppExe "Murmur.exe"
#define Model "google/gemma-4-E2B-it-qat-q4_0-gguf"
#define ModelFolder "google\gemma-4-E2B-it-qat-q4_0-gguf"
#define GenieXInstallUrl "https://geniex.aihub.qualcomm.com/en/run/cli/install"
#define ProjectUrl "https://github.com/Ethan21Dev/Murmur"
; Same name as src\Murmur.App\SingleInstance.cs, so Setup asks you to quit a running Murmur first.
#define AppMutexName "Local\Murmur.SingleInstance.6E1F3C52"

[Setup]
AppId={{8C4D1F57-2E3B-4A9E-9C6A-4D2B7E1F0A35}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Murmur
AppPublisherURL={#ProjectUrl}
AppSupportURL={#ProjectUrl}
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Murmur setup
DefaultDirName={localappdata}\Programs\Murmur
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
; Windows 11.
MinVersion=10.0.22000
AppMutex={#AppMutexName}
CloseApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=Murmur-Setup-{#AppVersion}-arm64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardImageFile=assets\wizard.bmp,assets\wizard-2x.bmp
WizardSmallImageFile=assets\wizard-small.bmp,assets\wizard-small-2x.bmp
SetupIconFile=assets\murmur.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
InfoBeforeFile=before-you-install.txt

[Messages]
WelcomeLabel2=This installs [name/ver] on your computer.%n%nMurmur is push-to-talk dictation that runs entirely on your laptop's NPU. Hold Alt + ` to speak, let go, and the words are typed where your cursor is.%n%nIt's built for Windows 11 laptops with a Snapdragon X chip (tested on the X Elite). The next page lists what it needs.

[Tasks]
Name: "desktopicon"; Description: "Add a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Push-to-talk dictation on the NPU"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Runs first, in its own window so GenieX's progress shows. Only offered when GenieX is
; installed and the model isn't downloaded yet.
Filename: "{code:GenieXPath}"; Parameters: "pull {#Model}"; WorkingDir: "{app}"; \
  Description: "Download the speech model now (about 4 GB; this can take a while)"; \
  StatusMsg: "Downloading the speech model. GenieX shows its progress in the other window..."; \
  Flags: postinstall waituntilterminated skipifsilent; Check: OfferModelDownload
Filename: "{app}\{#AppExe}"; Description: "Start Murmur"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
; Murmur's own record of the GenieX it started. Settings and logs are kept.
Type: files; Name: "{localappdata}\Murmur\geniex-started.json"

[Code]
var
  GenieXFound: String;
  GenieXPage: TOutputMsgWizardPage;

function FindGenieX(): String;
var
  Candidates: array of String;
  I: Integer;
begin
  Result := FileSearch('geniex.exe', GetEnv('PATH'));
  if Result <> '' then Exit;
  // The same folders Murmur itself looks in (GeniexLocator).
  SetArrayLength(Candidates, 6);
  Candidates[0] := ExpandConstant('{localappdata}\GenieX CLI\geniex.exe');
  Candidates[1] := ExpandConstant('{localappdata}\Programs\GenieX CLI\geniex.exe');
  Candidates[2] := ExpandConstant('{localappdata}\Programs\GenieX\geniex.exe');
  Candidates[3] := ExpandConstant('{localappdata}\GenieX\geniex.exe');
  Candidates[4] := ExpandConstant('{commonpf}\GenieX\geniex.exe');
  Candidates[5] := ExpandConstant('{%USERPROFILE}\.geniex\bin\geniex.exe');
  for I := 0 to GetArrayLength(Candidates) - 1 do
    if FileExists(Candidates[I]) then
    begin
      Result := Candidates[I];
      Exit;
    end;
  Result := '';
end;

function GenieXPath(Param: String): String;
begin
  Result := GenieXFound;
end;

function ModelDownloaded(): Boolean;
var
  Dir: String;
  Found: TFindRec;
begin
  Dir := ExpandConstant('{%USERPROFILE}\.cache\geniex\models\{#ModelFolder}');
  Result := False;
  if FindFirst(Dir + '\*.gguf', Found) then
  begin
    Result := True;
    FindClose(Found);
  end;
end;

function OfferModelDownload(): Boolean;
begin
  Result := (GenieXFound <> '') and not ModelDownloaded();
end;

function IsSnapdragonX(): Boolean;
var
  Name: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM, 'HARDWARE\DESCRIPTION\System\CentralProcessor\0', 'ProcessorNameString', Name) then
    Result := Pos('SNAPDRAGON', Uppercase(Name)) > 0;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not IsSnapdragonX() then
    Result := MsgBox('Murmur is built for laptops with a Snapdragon X chip, because it runs ' +
      'speech recognition on that chip''s Hexagon NPU. This computer''s processor doesn''t look like one, ' +
      'so Murmur will most likely not work here.' + #13#10#13#10 + 'Install anyway?',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  GenieXFound := FindGenieX();
end;

procedure InitializeWizard();
begin
  if GenieXFound = '' then
    GenieXPage := CreateOutputMsgPage(wpInfoBefore,
      'GenieX isn''t installed yet',
      'Murmur needs Qualcomm''s free GenieX runtime to run the speech model on the NPU.',
      'Setup couldn''t find GenieX on this computer. You can finish installing Murmur now, but it can''t dictate until GenieX is installed.' + #13#10#13#10 +
      'To install GenieX:' + #13#10 +
      '  1. Click Next to carry on, then open the GenieX install page from the last page of Setup (or go to geniex.aihub.qualcomm.com).' + #13#10 +
      '  2. Install the GenieX CLI for Windows on ARM.' + #13#10 +
      '  3. Download the speech model in PowerShell:' + #13#10 +
      '       geniex pull {#Model}' + #13#10 +
      '     It''s about 4 GB, so it can take a while.' + #13#10 +
      '  4. Start Murmur from the Start menu.');
end;

procedure CurPageChanged(CurPageID: Integer);
var
  ErrorCode: Integer;
begin
  if (CurPageID = wpFinished) and (GenieXFound = '') then
    if MsgBox('Open the GenieX install page in your browser now?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', '{#GenieXInstallUrl}', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Murmur's "Start when I sign in" entry, so Windows doesn't try to start a removed app.
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Murmur');
end;
