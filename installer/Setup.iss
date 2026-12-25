#define AppTitle "Crysis 2 VR"
#ifndef AppVersion
#define AppVersion "0.3.0"
#endif
#ifndef OutputName
#define OutputName "Crysis2VR-0.3.0-Setup"
#endif

[Setup]
#ifdef DisposableInstall
AppId=Crysis2VR-Disposable-20261217
Uninstallable=no
UsePreviousAppDir=no
#else
AppId={{E6F8F190-1318-45ED-B542-E3EA5516468F}
#endif
AppName={#AppTitle}
AppVersion={#AppVersion}
DefaultDirName={code:DefaultInstallDir}
#ifdef DisposableInstall
DefaultGroupName=Crysis 2 VR Installer Test
#else
DefaultGroupName=Crysis 2 VR
#endif
AllowNoIcons=no
DisableProgramGroupPage=yes
DisableDirPage=no
DisableWelcomePage=no
LicenseFile=..\licenses\Crytek-SDK-License.rtf
UninstallDisplayName={#AppTitle}
UninstallDisplayIcon={app}\Crysis2VR.ico
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
#ifndef DisposableInstall
AppMutex=Local\Crysis2-VR-Preview-Bootstrap,Local\Crysis2-VR-Campaign-Launcher
#endif
CloseApplications=no
RestartApplications=no
WizardStyle=modern
SetupIconFile=art\Crysis2VR.ico
WizardImageFile=art\wizard-portrait.png
WizardSmallImageFile=art\vr-helmet.png
OutputBaseFilename={#OutputName}
Compression=lzma2
SolidCompression=yes
SetupLogging=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{code:GetGameSource}\Engine\*"; DestDir: "{app}\game\Engine"; ExternalSize: {#EngineBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion; Check: InstallOriginalGame
Source: "{code:GetGameSource}\gamecrysis2\*"; DestDir: "{app}\game\gamecrysis2"; ExternalSize: {#GameBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion; Check: InstallOriginalGame
Source: "{code:GetGameSource}\patch\*"; DestDir: "{app}\game\patch"; ExternalSize: {#PatchBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion; Check: InstallOriginalGame
#include "engine-files.iss"
Source: "{tmp}\crysis2vr-system.cfg"; DestDir: "{app}\game"; DestName: "system.cfg"; ExternalSize: 1024; Flags: external ignoreversion; Check: InstallOriginalGame
Source: "game.cfg"; DestDir: "{app}\game\USER"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "profile-marker"; DestDir: "{app}"; DestName: ".crysis2vr-profile"; Attribs: hidden; Flags: onlyifdoesntexist uninsneveruninstall
#include PayloadFiles

#ifndef DisposableInstall
[Icons]
Name: "{group}\Crysis 2 VR"; Filename: "{app}\Play-Crysis2VR.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Crysis2VR.ico"
Name: "{group}\Crysis 2 VR (Quest Link)"; Filename: "{app}\Play-Crysis2VR.exe"; Parameters: "Link"; WorkingDir: "{app}"; IconFilename: "{app}\Crysis2VR.ico"
Name: "{group}\Crysis 2 VR (System OpenXR)"; Filename: "{app}\Play-Crysis2VR.exe"; Parameters: "System"; WorkingDir: "{app}"; IconFilename: "{app}\Crysis2VR.ico"
Name: "{autodesktop}\Crysis 2 VR"; Filename: "{app}\Play-Crysis2VR.exe"; WorkingDir: "{app}"; Tasks: desktopicon; IconFilename: "{app}\Crysis2VR.ico"

[Run]
Filename: "{app}\Play-Crysis2VR.exe"; Description: "Start Crysis 2 VR with Virtual Desktop"; Flags: postinstall nowait skipifsilent unchecked

#endif
[UninstallDelete]
Type: files; Name: "{app}\game\gamecrysis2\textures\c2vr\blank_optic_reticle.dds"
Type: files; Name: "{app}\game\gamecrysis2\objects\weapons\attachments\eotech\eotech.mtl"
Type: files; Name: "{app}\game\gamecrysis2\objects\weapons\attachments\scope_sniper\scope_sniper_zoom.mtl"
Type: files; Name: "{app}\game\gamecrysis2\objects\weapons\attachments\scope_assault\assault_scope.mtl"

[Code]
const
  SdkDownloadUrl = 'https://archive.org/download/crysis2-files/Files/Mod%20SDK%20v1.1/Crysis_2_ModSDK_1.1_1107.exe';
  SdkInstallerName = 'Crysis_2_ModSDK_1.1_1107.exe';
  SdkInstallerSHA256 = '86c6f0d4c64c41d838464438d803fe592519aee79c3d7caf01a025dcef2e4509';
  SdkInstallerSize = 436733056;
  FileAttributeDirectory = $10;
  FileAttributeReparsePoint = $400;

var
  SourcePage: TInputDirWizardPage;
  GameSource, EngineCheckDirectory: String;
  ReuseInstalledGame: Boolean;
  SourceNeedsSdk, AdjacentSdkChecked: Boolean;
  SdkStatus: TNewStaticText;
  SdkDownloadButton, SdkFileButton, SdkRecheckButton: TNewButton;
  VerifiedSdkPath: String;

#include "incremental-update.iss"

function WinFileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function DefaultInstallDir(Param: String): String;
begin
#ifdef DisposableInstall
  Result := ExpandConstant('{localappdata}\Programs\Crysis 2 VR Installer Test');
#else
  Result := ExpandConstant('{localappdata}\Programs\Crysis 2 VR');
#endif
end;

function FullPath(Path: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Trim(Path)));
end;

function PathIsWithin(Path, Parent: String): Boolean;
begin
  Result := (CompareText(Path, Parent) = 0) or
    (Pos(LowerCase(AddBackslash(Parent)), LowerCase(Path)) = 1);
end;

function PathHasReparsePoint(Path: String): Boolean;
var
  Attributes: Cardinal;
  Parent: String;
begin
  Result := False;
  while Path <> '' do
  begin
    Attributes := WinFileAttributes(Path);
    if (Attributes <> $FFFFFFFF) and ((Attributes and FileAttributeReparsePoint) <> 0) then
    begin
      Result := True;
      Exit;
    end;
    Parent := ExtractFileDir(Path);
    if Parent = Path then Exit;
    Path := Parent;
  end;
end;

function IsLocalDrivePath(Path: String): Boolean;
begin
  Result := (Length(Path) >= 3) and (Copy(Path, 2, 2) = ':\');
end;

function IsEmptyOrMissingDir(Path: String): Boolean;
var
  Item: TFindRec;
begin
  Result := not FileExists(Path);
  if not Result or not DirExists(Path) then Exit;
  if FindFirst(AddBackslash(Path) + '*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        Result := False;
        Exit;
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function FindOriginalGame: String;
var
  SteamPath, Candidate: String;
begin
  Result := GetPreviousData('OriginalGameDirectory', '');
  if Result <> '' then Exit;
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', SteamPath) then
  begin
    StringChangeEx(SteamPath, '/', '\', True);
    Candidate := AddBackslash(SteamPath) + 'steamapps\common\';
    if FileExists(Candidate + 'Crytoo\bin32\Crysis2.exe') then
      Result := Candidate + 'Crytoo'
    else if FileExists(Candidate + 'Crysis 2\bin32\Crysis2.exe') then
      Result := Candidate + 'Crysis 2';
  end;
end;

function ValidateSource: String; forward;

procedure ShowSdkStatus(Problem: String; Verified: Boolean);
begin
  SdkStatus.Visible := SourceNeedsSdk or Verified;
  SdkDownloadButton.Visible := SourceNeedsSdk;
  SdkFileButton.Visible := SourceNeedsSdk;
  SdkRecheckButton.Visible := SourceNeedsSdk;
  if VerifiedSdkPath = '' then
    SdkFileButton.Caption := 'Check SDK file'
  else
    SdkFileButton.Caption := 'Run verified SDK';
  if Verified then
    SdkStatus.Caption := 'Mod SDK 1.1 verified. Select Next to continue.'
  else if VerifiedSdkPath <> '' then
    SdkStatus.Caption := 'The file matches the verified Crytek installer. Select Run verified SDK, install it into the game folder above, then select Recheck.'
  else
    SdkStatus.Caption := Problem;
end;

procedure OpenSdkDownload(Sender: TObject);
var
  ErrorCode: Integer;
begin
  if ShellExec('open', SdkDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
    Log('Opened the Mod SDK 1.1 download page: ' + SdkDownloadUrl)
  else
  begin
    Log('Could not open the Mod SDK download page. Windows error: ' + IntToStr(ErrorCode));
    MsgBox('Open this SDK 1.1 download page in your browser.' + #13#10#13#10 + SdkDownloadUrl,
      mbInformation, MB_OK);
  end;
end;

procedure RecheckSdk(Sender: TObject);
var
  Problem: String;
begin
  Problem := ValidateSource;
  ShowSdkStatus(Problem, Problem = '');
  if Problem = '' then
    Log('Mod SDK 1.1 verified after recheck.')
  else if not SourceNeedsSdk then
    MsgBox(Problem, mbError, MB_OK);
end;

procedure CheckOrRunSdk(Sender: TObject);
var
  Chosen, Staged, SourceFolder: String;
  Size: Int64;
  ResultCode: Integer;
begin
  if VerifiedSdkPath <> '' then
  begin
    if not FileExists(VerifiedSdkPath) or
       (CompareText(GetSHA256OfFile(VerifiedSdkPath), SdkInstallerSHA256) <> 0) then
    begin
      VerifiedSdkPath := '';
      ShowSdkStatus('The staged SDK file changed. Select Check SDK file to verify it again.', False);
      Exit;
    end;
    if ShellExec('open', VerifiedSdkPath, '', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode) then
      RecheckSdk(Sender)
    else
      MsgBox('Windows could not open the verified Crytek installer. ' + SysErrorMessage(ResultCode),
        mbError, MB_OK);
    Exit;
  end;

  SourceFolder := ExpandConstant('{src}');
  Chosen := AddBackslash(SourceFolder) + SdkInstallerName;
  if (not AdjacentSdkChecked) and FileExists(Chosen) then
    AdjacentSdkChecked := True
  else
  begin
    Chosen := '';
    if not GetOpenFileName('Select the Crytek Mod SDK 1.1 installer', Chosen, SourceFolder,
      'Windows installers (*.exe)|*.exe', 'exe') then Exit;
  end;

  if not FileSize64(Chosen, Size) or (Size <> SdkInstallerSize) then
  begin
    Log('Rejected an SDK installer because its size did not match.');
    ShowSdkStatus('That file has the wrong size for the verified Crytek installer. Select Check SDK file to try again.', False);
    Exit;
  end;

  Staged := ExpandConstant('{tmp}\') + SdkInstallerName;
  if not CopyFile(Chosen, Staged, False) then
  begin
    ShowSdkStatus('Setup could not copy the SDK installer to its temporary folder.', False);
    Exit;
  end;
  if CompareText(GetSHA256OfFile(Staged), SdkInstallerSHA256) <> 0 then
  begin
    DeleteFile(Staged);
    Log('Rejected an SDK installer because its SHA-256 did not match.');
    ShowSdkStatus('That file failed the SHA-256 check. Select Check SDK file to try another copy.', False);
    Exit;
  end;
  VerifiedSdkPath := Staged;
  Log('Verified the original Crytek SDK installer against the pinned SHA-256.');
  ShowSdkStatus('', False);
end;

procedure InitializeWizard;
var
  StatusTop, ButtonTop: Integer;
begin
  LoadPayloadManifest;
  SourcePage := CreateInputDirPage(wpSelectDir, 'Locate your original copy',
    'Select the folder containing your original Crysis 2 installation.',
    'Setup copies the game files it needs into a separate Crysis 2 VR folder.',
    False, '');
  SourcePage.Add('Original game folder');
  SourcePage.Values[0] := ExpandConstant('{param:GAME|}');
  if SourcePage.Values[0] = '' then SourcePage.Values[0] := FindOriginalGame;

  StatusTop := SourcePage.Edits[0].Top + SourcePage.Edits[0].Height + ScaleY(17);
  SdkStatus := TNewStaticText.Create(WizardForm);
  SdkStatus.Parent := SourcePage.Surface;
  SdkStatus.AutoSize := False;
  SdkStatus.WordWrap := True;
  SdkStatus.SetBounds(0, StatusTop, SourcePage.SurfaceWidth, ScaleY(54));

  ButtonTop := SdkStatus.Top + SdkStatus.Height + ScaleY(7);
  SdkDownloadButton := TNewButton.Create(WizardForm);
  SdkDownloadButton.Parent := SourcePage.Surface;
  SdkDownloadButton.Caption := 'Get SDK 1.1';
  SdkDownloadButton.SetBounds(0, ButtonTop, ScaleX(112), ScaleY(25));
  SdkDownloadButton.OnClick := @OpenSdkDownload;

  SdkFileButton := TNewButton.Create(WizardForm);
  SdkFileButton.Parent := SourcePage.Surface;
  SdkFileButton.SetBounds(SdkDownloadButton.Left + SdkDownloadButton.Width + ScaleX(10),
    ButtonTop, ScaleX(126), ScaleY(25));
  SdkFileButton.OnClick := @CheckOrRunSdk;

  SdkRecheckButton := TNewButton.Create(WizardForm);
  SdkRecheckButton.Parent := SourcePage.Surface;
  SdkRecheckButton.Caption := 'Recheck';
  SdkRecheckButton.SetBounds(SdkFileButton.Left + SdkFileButton.Width + ScaleX(10),
    ButtonTop, ScaleX(92), ScaleY(25));
  SdkRecheckButton.OnClick := @RecheckSdk;
  ShowSdkStatus('', False);
end;

function GetGameSource(Param: String): String;
begin
  Result := GameSource;
end;

function CheckEngineHash(Name, Expected: String): Boolean;
var
  Path: String;
begin
  Path := AddBackslash(EngineCheckDirectory) + 'Bin64\' + Name;
  Result := FileExists(Path) and not PathHasReparsePoint(Path);
  if Result then Result := CompareText(GetSHA256OfFile(Path), Expected) = 0;
end;

#include "engine-checks.iss"
#include "source-checks.iss"

function HasGameArchives(Path: String): Boolean;
begin
  Path := AddBackslash(Path);
  Result := FileExists(Path + 'system.cfg') and FileExists(Path + 'Engine\Engine.pak') and
    FileExists(Path + 'gamecrysis2\GameData.pak') and FileExists(Path + 'gamecrysis2\Objects.pak') and
    FileExists(Path + 'gamecrysis2\Scripts.pak') and FileExists(Path + 'gamecrysis2\Videos.pak') and
    FileExists(Path + 'patch\patch1.pak');
end;

function HasProfileMarker(Target: String): Boolean;
var
  Marker: String;
begin
  Marker := AddBackslash(Target) + '.crysis2vr-profile';
  Result := FileExists(Marker) and not PathHasReparsePoint(Marker);
  if Result then
    Result := CompareText(GetSHA256OfFile(Marker), '{#ProfileMarkerHash}') = 0;
end;

function CanReuseInstalledGame(Target: String): Boolean;
begin
  Result := False;
  if not HasProfileMarker(Target) then Exit;
  EngineCheckDirectory := AddBackslash(Target) + 'game';
  if not HasGameArchives(EngineCheckDirectory) then Exit;
  Result := VerifyEngineFiles = '';
end;

function ValidateSource: String;
var
  Version, Path: String;
begin
  SourceNeedsSdk := False;
  Path := Trim(SourcePage.Values[0]);
  if Path = '' then
  begin
    Result := 'Choose your original Crysis 2 installation folder.';
    Exit;
  end;
  GameSource := FullPath(Path);
  if not IsLocalDrivePath(GameSource) or PathHasReparsePoint(GameSource) or
    not GetVersionNumbersString(AddBackslash(GameSource) + 'bin32\Crysis2.exe', Version) then
  begin
    Result := 'Choose the original Crysis 2 installation on a local drive. The folder must contain bin32\Crysis2.exe.';
    Exit;
  end;
  if Pos('1.9.', Version) <> 1 then
  begin
    Result := 'Crysis 2 VR requires the original Crysis 2 patched to version 1.9.';
    Exit;
  end;

  if not HasGameArchives(GameSource) then
  begin
    Result := 'Some original game files are missing. Verify Crysis 2 before starting Setup again.';
    Exit;
  end;

  EngineCheckDirectory := GameSource;
  Result := VerifyEngineFiles;
  SourceNeedsSdk := Result <> '';
  if SourceNeedsSdk then
    Result := 'Mod SDK 1.1 is missing or differs from the tested build. Install it into the original game folder above, then select Recheck.' +
      ' File to check: Bin64\' + Result;
end;

function ValidateDestination(OriginalGame: String): String;
var
  Target: String;
begin
  Result := '';
  Target := FullPath(WizardDirValue);
  if not IsLocalDrivePath(Target) or (Length(Target) <= 3) or PathHasReparsePoint(Target) then
    Result := 'Choose a separate folder on a local drive.'
  else if (OriginalGame <> '') and
    (PathIsWithin(Target, OriginalGame) or PathIsWithin(OriginalGame, Target)) then
    Result := 'Choose a folder outside the original Crysis 2 installation.'
  else if not IsEmptyOrMissingDir(Target) and not HasProfileMarker(Target) then
    Result := 'Choose an existing Crysis 2 VR folder or an empty folder for a new install.';
end;

function ShouldSkipPage(PageId: Integer): Boolean;
begin
  Result := (PageId = SourcePage.ID) and ReuseInstalledGame;
end;

function NextButtonClick(PageId: Integer): Boolean;
var
  Problem, Advisory: String;
begin
  Problem := '';
  if PageId = SourcePage.ID then
  begin
    Problem := ValidateSource;
    ShowSdkStatus(Problem, False);
    if SourceNeedsSdk and not WizardSilent then
    begin
      Log(Problem);
      Result := False;
      Exit;
    end;
    if Problem = '' then
    begin
      Advisory := SourceContentAdvisory;
      if Advisory <> '' then
      begin
        Log('Source content advisory: ' + Advisory);
        if not WizardSilent then
        begin
          Result := SuppressibleMsgBox(Advisory + #13#10#13#10 + 'Continue with this folder?',
            mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) = IDYES;
          Exit;
        end;
      end;
    end;
  end;
  if PageId = wpSelectDir then
  begin
    ReuseInstalledGame := False;
    Problem := ValidateDestination('');
    if (Problem = '') and HasProfileMarker(FullPath(WizardDirValue)) then
    begin
      ReuseInstalledGame := CanReuseInstalledGame(FullPath(WizardDirValue));
      Advisory := 'Setup found an existing Crysis 2 VR installation. ';
      if ReuseInstalledGame then
        Advisory := Advisory + 'Continuing will overwrite mod files that differ from this release.'
      else
        Advisory := Advisory + 'Continuing with repair will overwrite the installed game and mod files.';
      Advisory := Advisory + #13#10#13#10 + 'Your saves and VR settings will be kept. Select OK to continue or Cancel to go back.';
      Log(Advisory);
      if not WizardSilent then
      begin
        Result := MsgBox(Advisory, mbConfirmation, MB_OKCANCEL or MB_DEFBUTTON2) = IDOK;
        Exit;
      end;
    end;
  end;
  Result := Problem = '';
  if not Result then
  begin
    Log(Problem);
    SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
  end;
end;

function FolderBytes(Path: String; var Size: Int64): Boolean;
var
  Item: TFindRec;
  Child: String;
begin
  Result := DirExists(Path) and not PathHasReparsePoint(Path);
  if not Result or not FindFirst(AddBackslash(Path) + '*', Item) then Exit;
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        Child := AddBackslash(Path) + Item.Name;
        if (Item.Attributes and FileAttributeReparsePoint) <> 0 then
        begin
          Result := False;
          Exit;
        end;
        if (Item.Attributes and FileAttributeDirectory) <> 0 then
        begin
          if not FolderBytes(Child, Size) then
          begin
            Result := False;
            Exit;
          end;
        end
        else
          Size := Size + Item.SizeHigh * Int64(4294967296) + Item.SizeLow;
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function WriteGameConfig: Boolean;
var
  Lines: TArrayOfString;
  Line, Key, Config: String;
  Index, EqualsAt: Integer;
begin
  Result := False;
  if not LoadStringsFromFile(AddBackslash(GameSource) + 'system.cfg', Lines) then Exit;
  Config := '';
  for Index := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Lines[Index];
    EqualsAt := Pos('=', Line);
    Key := LowerCase(Trim(Copy(Line, 1, EqualsAt - 1)));
    if (Key <> 'sys_user_folder') and (Key <> 'r_shadercompilerserver') then
      Config := Config + Line + #13#10;
  end;
  Config := Config + 'sys_user_folder=""' + #13#10;
  Result := SaveStringToFile(ExpandConstant('{tmp}\crysis2vr-system.cfg'), AnsiString(Config), False);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path, Target: String;
  Needed, Free, Total, Existing: Int64;
begin
  Result := ValidateDestination('');
  if Result <> '' then Exit;
  Target := FullPath(WizardDirValue);
  Existing := 0;
  if DirExists(Target) and not FolderBytes(Target, Existing) then
  begin
    Result := 'Choose a destination without Windows links inside the installation folder.';
    Exit;
  end;
  ReuseInstalledGame := CanReuseInstalledGame(Target);
  if ReuseInstalledGame then
  begin
    GameSource := FindOriginalGame;
    Needed := PreparePayloadUpdate(Target);
  end
  else
  begin
    Result := ValidateSource;
    if Result <> '' then Exit;
    Result := ValidateDestination(GameSource);
    if Result <> '' then Exit;
    Path := AddBackslash(GameSource);
    Needed := 250 * 1024 * 1024;
    if not FolderBytes(Path + 'Engine', Needed) or not FolderBytes(Path + 'gamecrysis2', Needed) or
      not FolderBytes(Path + 'patch', Needed) or PathHasReparsePoint(Path + 'Bin64') then
    begin
      Result := 'Setup requires local game files. Check the original folders for missing directories or Windows links.';
      Exit;
    end;
    if not WriteGameConfig then
    begin
      Result := 'Setup could not prepare the separate game configuration.';
      Exit;
    end;
  end;

  if not GetSpaceOnDisk64(ExtractFileDrive(Target) + '\', Free, Total) or (Free < Needed) then
  begin
    Result := 'Setup needs ' + IntToStr((Needed + 1048575) div 1048576) + ' MB free in the destination.';
    Exit;
  end;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  if GameSource <> '' then
    SetPreviousData(PreviousDataKey, 'OriginalGameDirectory', GameSource);
end;
