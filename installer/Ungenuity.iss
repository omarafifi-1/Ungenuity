; -- Ungenuity.iss --
; Inno Setup 6.6+ / 7 download-on-demand installer for Ungenuity
;
; Optional preprocessor overrides:
;   /DMyAppVersion=2.0.0
;   /DEqApoSha256=<64-hex-sha256>
;
; To populate EqApoSha256:
;   1. Download EqualizerAPO-x64-1.4.2.exe from SourceForge:
;      https://downloads.sourceforge.net/project/equalizerapo/1.4.2/EqualizerAPO-x64-1.4.2.exe
;   2. Compute its SHA-256 hash in PowerShell:
;      (Get-FileHash .\EqualizerAPO-x64-1.4.2.exe -Algorithm SHA256).Hash.ToLowerInvariant()
;   3. Either set #define EqApoSha256 "<hash>" below or pass /DEqApoSha256=<hash> to ISCC.exe
;      (or pass -EqApoSha256 <hash> to scripts\build-release.ps1).

#ifndef MyAppVersion
  #define MyAppVersion "2.2.1"
#endif

#ifndef EqApoSha256
  #define EqApoSha256 "7403be7427bbe1936a40dded082829b6e217fc4f5990fee5cba501f0ae055afa"
#endif

#define MyAppName "Ungenuity"
#define MyAppPublisher "Ungenuity"
#define MyAppExeName "Ungenuity.exe"
#define MyAppURL "https://github.com/omarafifi-1/Ungenuity"
#define RnNoiseSha256 "7fc1a031438c27cb5731bdd4b627cc890387752c26436fd7e7b29a9c67cc708e"

#if FileExists("..\LICENSE")
  #define LicenseSource "..\LICENSE"
#else
  #define LicenseSource "..\LICENCE"
#endif

[Setup]
AppId={{8C3F4D19-2B7E-4A65-9D1C-5E4A7B2F8301}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
UsePreviousTasks=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UsedUserAreasWarning=no
WizardStyle=modern dynamic
ArchiveExtraction=full
SetupIconFile=..\src\Ungenuity.App.Avalonia\Assets\Icons\ungenuity.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
CloseApplications=force
CloseApplicationsFilter=*.exe
OutputDir=..\artifacts\release
OutputBaseFilename=Ungenuity-Setup-v{#MyAppVersion}-win-x64
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "equalizerapo"; Description: "Download & launch Equalizer APO 1.4.2 installer (required for EQ, Mic DSP & HeSuVi)"; GroupDescription: "Optional audio dependencies (downloaded on demand):"
Name: "soundvolumeview"; Description: "Download SoundVolumeView (required for Windows Spatial Audio switching)"; GroupDescription: "Optional audio dependencies (downloaded on demand):"
Name: "rnnoise"; Description: "Download RNNoise VST v1.22 (optional, for AI Noise Suppression)"; GroupDescription: "Optional audio dependencies (downloaded on demand):"
Name: "desktopicon"; Description: "Create a Desktop shortcut"; GroupDescription: "Additional options:"; Flags: unchecked
Name: "startup"; Description: "Launch Ungenuity when Windows starts"; GroupDescription: "Additional options:"; Flags: unchecked

[Files]
; Bundle ONLY Ungenuity's single-file published output and license.
; Equalizer APO, SoundVolumeView, and RNNoise are downloaded on demand if selected.
Source: "..\artifacts\publish\win-x64\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Excludes: "{#MyAppExeName},*.pdb,SoundVolumeView*,Tools\*"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#LicenseSource}"; DestDir: "{app}"; DestName: "LICENSE"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Matches AvaloniaPlatformShellService (HKCU\Software\Microsoft\Windows\CurrentVersion\Run, value "Ungenuity")
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Ungenuity"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{tmp}\EqualizerAPO-x64-1.4.2.exe"; Description: "Run Equalizer APO 1.4.2 installer"; Flags: waituntilterminated skipifsilent; Check: ShouldRunEqualizerApoInstaller
Filename: "{sys}\icacls.exe"; Parameters: """{code:GetEqualizerApoConfigDir}"" /grant *S-1-5-32-545:(OI)(CI)M /T /C"; Flags: runhidden waituntilterminated skipifsilent; Check: ShouldGrantEqualizerApoConfigPermissionsAfterEqApoInstall
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall runasoriginaluser

[UninstallDelete]
; Clean up SoundVolumeView on uninstall, but preserve user profiles in %AppData%\Ungenuity\
Type: filesandordirs; Name: "{app}\Tools\SoundVolumeView"
Type: dirifempty; Name: "{app}\Tools"

[Code]
const
  EqApoUrl = 'https://downloads.sourceforge.net/project/equalizerapo/1.4.2/EqualizerAPO-x64-1.4.2.exe';
  EqApoFileName = 'EqualizerAPO-x64-1.4.2.exe';
  SoundVolumeViewUrl = 'https://www.nirsoft.net/utils/soundvolumeview-x64.zip';
  SoundVolumeViewFileName = 'soundvolumeview-x64.zip';
  RnNoiseUrl = 'https://github.com/werman/noise-suppression-for-voice/releases/download/v1.22/win-rnnoise.zip';
  RnNoiseFileName = 'win-rnnoise.zip';

var
  DownloadPage: TDownloadWizardPage;
  EqApoDownloaded: Boolean;
  SoundVolumeViewDownloaded: Boolean;
  RnNoiseDownloaded: Boolean;

function GetEqualizerApoRoot(): String;
var
  InstallPath: String;
begin
  InstallPath := '';
  if RegQueryStringValue(HKLM, 'SOFTWARE\EqualizerAPO', 'InstallPath', InstallPath) and (Trim(InstallPath) <> '') then
    Result := RemoveBackslashUnlessRoot(Trim(InstallPath))
  else
    Result := ExpandConstant('{autopf}\EqualizerAPO');
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if (ProgressMax > 0) and (Progress = ProgressMax) then
    Log(Format('Downloaded %s (%d bytes).', [FileName, Progress]));
  Result := True;
end;

function OnExtractionProgress(const ArchiveName, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

function ShouldRunEqualizerApoInstaller(): Boolean;
begin
  Result := EqApoDownloaded and FileExists(ExpandConstant('{tmp}\' + EqApoFileName));
end;

function GetEqualizerApoConfigDir(Param: String): String;
begin
  Result := AddBackslash(GetEqualizerApoRoot()) + 'config';
end;

function ShouldGrantEqualizerApoConfigPermissionsAfterEqApoInstall(): Boolean;
begin
  Result := ShouldRunEqualizerApoInstaller() and DirExists(GetEqualizerApoConfigDir(''));
end;

procedure GrantEqualizerApoConfigPermissionsPostInstall();
var
  ConfigDir: String;
  Params: String;
  ResultCode: Integer;
begin
  ConfigDir := GetEqualizerApoConfigDir('');
  if not DirExists(ConfigDir) then
  begin
    Log('Equalizer APO config directory not found (' + ConfigDir + '); skipping ACL grant.');
    Exit;
  end;

  Params := '"' + ConfigDir + '" /grant *S-1-5-32-545:(OI)(CI)M /T /C';
  if Exec(
       ExpandConstant('{sys}\icacls.exe'),
       Params,
       '',
       SW_HIDE,
       ewWaitUntilTerminated,
       ResultCode) then
  begin
    Log(Format('icacls %s exited with code %d.', [Params, ResultCode]));
  end
  else
  begin
    Log('Failed to launch icacls.exe for ' + ConfigDir + ' (non-fatal).');
  end;
end;

function ShouldSkipDirectory(const DirName: String; const Skip32BitAndVst3: Boolean): Boolean;
var
  LowerName: String;
begin
  LowerName := Lowercase(DirName);
  Result := (LowerName = '.') or (LowerName = '..');
  if Result or (not Skip32BitAndVst3) then
    Exit;

  if (LowerName = 'x86') or (LowerName = 'win32') or (LowerName = '32') or
     (LowerName = '32bit') or (LowerName = '32-bit') then
  begin
    Result := True;
    Exit;
  end;

  if (Length(LowerName) >= 5) and (Copy(LowerName, Length(LowerName) - 4, 5) = '.vst3') then
    Result := True;
end;

function FindFileRecursive(const RootDir, TargetFileName: String; const Skip32BitAndVst3: Boolean): String;
var
  FindRec: TFindRec;
  SearchBase: String;
  Candidate: String;
begin
  Result := '';
  SearchBase := AddBackslash(RootDir);

  if FindFirst(SearchBase + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        begin
          if CompareText(FindRec.Name, TargetFileName) = 0 then
          begin
            Result := SearchBase + FindRec.Name;
            Exit;
          end;
        end
        else if not ShouldSkipDirectory(FindRec.Name, Skip32BitAndVst3) then
        begin
          Candidate := FindFileRecursive(SearchBase + FindRec.Name, TargetFileName, Skip32BitAndVst3);
          if Candidate <> '' then
          begin
            Result := Candidate;
            Exit;
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function FindRnNoiseDll(const RootDir: String): String;
begin
  Result := FindFileRecursive(RootDir, 'rnnoise_mono.dll', True);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'librnnoise_vst.dll', True);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'rnnoise_stereo.dll', True);
end;

function FindRnNoiseLicense(const RootDir: String): String;
begin
  Result := FindFileRecursive(RootDir, 'LICENSE', False);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'LICENSE.txt', False);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'LICENSE.md', False);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'COPYING', False);
  if Result <> '' then
    Exit;

  Result := FindFileRecursive(RootDir, 'LICENCE', False);
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), @OnDownloadProgress);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;

  EqApoDownloaded := False;
  SoundVolumeViewDownloaded := False;
  RnNoiseDownloaded := False;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  WantEqApo: Boolean;
  WantSvv: Boolean;
  WantRnNoise: Boolean;
  EqApoHash: String;
  ErrorText: String;
  Choice: Integer;
  Done: Boolean;
begin
  Result := True;
  if CurPageID <> wpReady then
    Exit;

  EqApoDownloaded := False;
  SoundVolumeViewDownloaded := False;
  RnNoiseDownloaded := False;

  WantEqApo := WizardIsTaskSelected('equalizerapo');
  WantSvv := WizardIsTaskSelected('soundvolumeview');
  WantRnNoise := WizardIsTaskSelected('rnnoise');

  if (not WantEqApo) and (not WantSvv) and (not WantRnNoise) then
    Exit;

  EqApoHash := Trim('{#EqApoSha256}');
  Done := False;

  while not Done do
  begin
    DownloadPage.Clear;

    if WantEqApo then
    begin
      if EqApoHash = '' then
        Log('Equalizer APO SHA-256 verification skipped because EqApoSha256 is empty. Pass /DEqApoSha256=<hash> to enable pinning.')
      else
        Log('Equalizer APO SHA-256 pinning enabled.');
      DownloadPage.Add(EqApoUrl, EqApoFileName, EqApoHash);
    end;

    if WantSvv then
      DownloadPage.Add(SoundVolumeViewUrl, SoundVolumeViewFileName, '');

    if WantRnNoise then
      DownloadPage.Add(RnNoiseUrl, RnNoiseFileName, '{#RnNoiseSha256}');

    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        EqApoDownloaded := WantEqApo;
        SoundVolumeViewDownloaded := WantSvv;
        RnNoiseDownloaded := WantRnNoise;
        Result := True;
        Done := True;
      except
        if DownloadPage.AbortedByUser then
        begin
          Log('Optional dependency download was cancelled by the user.');
          Choice := SuppressibleMsgBox(
            'Optional component download was cancelled.' + #13#10#13#10 +
            'Do you want to continue installing Ungenuity without the optional downloads?',
            mbConfirmation, MB_YESNO, IDYES);
          Result := (Choice = IDYES);
          Done := True;
        end
        else
        begin
          ErrorText := Format('%s: %s', [DownloadPage.LastBaseNameOrUrl, GetExceptionMessage]);
          Log('Download failed: ' + ErrorText);
          Choice := SuppressibleMsgBox(
            'Failed to download an optional audio component:' + #13#10 +
            AddPeriod(ErrorText) + #13#10#13#10 +
            'Click Retry to try downloading again, Ignore to install Ungenuity without these optional components, or Abort to go back.',
            mbError, MB_ABORTRETRYIGNORE, IDIGNORE);

          if Choice = IDRETRY then
          begin
            // Retry loop
          end
          else if Choice = IDIGNORE then
          begin
            Log('User chose to continue installing Ungenuity without failed optional downloads.');
            Result := True;
            Done := True;
          end
          else
          begin
            Result := False;
            Done := True;
          end;
        end;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

procedure ExtractSoundVolumeViewPostInstall();
var
  ZipPath: String;
  DestDir: String;
  Done: Boolean;
  Choice: Integer;
begin
  ZipPath := ExpandConstant('{tmp}\' + SoundVolumeViewFileName);
  if (not SoundVolumeViewDownloaded) or (not FileExists(ZipPath)) then
    Exit;

  DestDir := ExpandConstant('{app}\Tools\SoundVolumeView');
  Done := False;

  while not Done do
  begin
    try
      if not ForceDirectories(DestDir) then
        RaiseException('Could not create directory: ' + DestDir);

      ExtractArchive(ZipPath, DestDir, '', True, @OnExtractionProgress);
      Log('Extracted SoundVolumeView package to ' + DestDir);
      Done := True;
    except
      Log('SoundVolumeView extraction failed: ' + GetExceptionMessage);
      Choice := SuppressibleMsgBox(
        'Failed to extract SoundVolumeView into "' + DestDir + '":' + #13#10 +
        GetExceptionMessage + #13#10#13#10 +
        'Ungenuity has been installed. Click Retry to extract SoundVolumeView again, or Cancel to skip SoundVolumeView.',
        mbError, MB_RETRYCANCEL, IDCANCEL);
      if Choice <> IDRETRY then
        Done := True;
    end;
  end;
end;

procedure InstallRnNoisePostInstall();
var
  ZipPath: String;
  TempExtractDir: String;
  VstPluginsDir: String;
  DllSourcePath: String;
  DllDestPath: String;
  LicenseSourcePath: String;
  Done: Boolean;
  Choice: Integer;
begin
  ZipPath := ExpandConstant('{tmp}\' + RnNoiseFileName);
  if (not RnNoiseDownloaded) or (not FileExists(ZipPath)) then
    Exit;

  TempExtractDir := ExpandConstant('{tmp}\rnnoise');
  Done := False;

  while not Done do
  begin
    try
      if not ForceDirectories(TempExtractDir) then
        RaiseException('Could not create temporary extraction directory: ' + TempExtractDir);

      ExtractArchive(ZipPath, TempExtractDir, '', True, @OnExtractionProgress);

      DllSourcePath := FindRnNoiseDll(TempExtractDir);

      if DllSourcePath = '' then
        RaiseException('Could not locate a 64-bit RNNoise VST2 DLL (rnnoise_mono.dll, librnnoise_vst.dll, or rnnoise_stereo.dll) inside ' + RnNoiseFileName + '.');

      VstPluginsDir := AddBackslash(GetEqualizerApoRoot()) + 'VSTPlugins';
      if not ForceDirectories(VstPluginsDir) then
        RaiseException('Could not create Equalizer APO VSTPlugins directory: ' + VstPluginsDir);

      DllDestPath := AddBackslash(VstPluginsDir) + ExtractFileName(DllSourcePath);
      if not CopyFile(DllSourcePath, DllDestPath, False) then
        RaiseException('Failed to copy RNNoise VST2 DLL to ' + DllDestPath);

      Log('Installed RNNoise VST2 plugin to ' + DllDestPath);

      LicenseSourcePath := FindRnNoiseLicense(TempExtractDir);

      if LicenseSourcePath <> '' then
      begin
        if CopyFile(LicenseSourcePath, AddBackslash(VstPluginsDir) + 'RNNoise-LICENSE.txt', False) then
          Log('Copied RNNoise license file to ' + VstPluginsDir);
      end;

      Done := True;
    except
      Log('RNNoise installation failed: ' + GetExceptionMessage);
      Choice := SuppressibleMsgBox(
        'Failed to extract or install the RNNoise VST2 plugin:' + #13#10 +
        GetExceptionMessage + #13#10#13#10 +
        'Ungenuity has been installed. Click Retry to try again, or Cancel to skip RNNoise installation.',
        mbError, MB_RETRYCANCEL, IDCANCEL);
      if Choice <> IDRETRY then
        Done := True;
    end;
  end;
end;

function IsUngenuityRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if Exec(
       ExpandConstant('{sys}\cmd.exe'),
       '/C tasklist /FI "IMAGENAME eq {#MyAppExeName}" /NH | find /I "{#MyAppExeName}"',
       '',
       SW_HIDE,
       ewWaitUntilTerminated,
       ResultCode) then
  begin
    Result := (ResultCode = 0);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Attempt: Integer;
  ResultCode: Integer;
begin
  Result := '';

  // Allow any running instance (such as an in-app updater) up to 2.5s to dispose HID handles and exit cleanly.
  for Attempt := 1 to 10 do
  begin
    if not IsUngenuityRunning() then
      Exit;

    Log(Format('Waiting for {#MyAppExeName} to exit (attempt %d/10)...', [Attempt]));
    Sleep(250);
  end;

  if IsUngenuityRunning() then
  begin
    Log('{#MyAppExeName} is still running after 2.5s grace period; terminating with taskkill.');
    Exec(
      ExpandConstant('{sys}\taskkill.exe'),
      '/IM {#MyAppExeName} /F',
      '',
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode);
    Log(Format('taskkill /IM {#MyAppExeName} /F exited with code %d.', [ResultCode]));
    Sleep(300);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    ExtractSoundVolumeViewPostInstall();
    InstallRnNoisePostInstall();
    GrantEqualizerApoConfigPermissionsPostInstall();
  end;
end;
