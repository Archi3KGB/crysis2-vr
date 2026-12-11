#define AppTitle "Crysis 2 VR Preview"
#define AppVersion "0.2.0.20261211"

[Setup]
#ifdef DisposableInstall
AppId=Crysis2VR-Disposable-20261211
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
DisableWelcomePage=no
LicenseFile=..\licenses\Crytek-SDK-License.rtf
UninstallDisplayName={#AppTitle}
UninstallDisplayIcon={app}\Play-Crysis2VR.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=Local\Crysis2-VR-Preview-Bootstrap,Local\Crysis2-VR-Campaign-Launcher
CloseApplications=no
RestartApplications=no
WizardStyle=modern
OutputBaseFilename=Crysis2VR-Preview-2026-12-11-Setup
Compression=lzma2
SolidCompression=yes
SetupLogging=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{code:GetGameSource}\Engine\*"; DestDir: "{app}\game\Engine"; ExternalSize: {#EngineBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion
Source: "{code:GetGameSource}\gamecrysis2\*"; DestDir: "{app}\game\gamecrysis2"; ExternalSize: {#GameBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion
Source: "{code:GetGameSource}\patch\*"; DestDir: "{app}\game\patch"; ExternalSize: {#PatchBytes}; Flags: external recursesubdirs createallsubdirs ignoreversion
#include "engine-files.iss"
Source: "{tmp}\crysis2vr-system.cfg"; DestDir: "{app}\game"; DestName: "system.cfg"; ExternalSize: 1024; Flags: external ignoreversion
Source: "game.cfg"; DestDir: "{app}\game\USER"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "profile-marker"; DestDir: "{app}"; DestName: ".crysis2vr-profile"; Attribs: hidden; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#ReleaseRoot}\bridge\*"; DestDir: "{app}\bridge"; Flags: ignoreversion
Source: "{#ReleaseRoot}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "{#ReleaseRoot}\payload\gamecrysis2\*"; DestDir: "{app}\game\gamecrysis2"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "{#ReleaseRoot}\payload\Crysis2VR-Campaign.exe"; DestDir: "{app}\game\Bin64"; Flags: ignoreversion
Source: "{#ReleaseRoot}\Play-Crysis2VR.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseRoot}\Play-Crysis2VR.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseRoot}\Play-Crysis2VR.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "Play-Crysis2VR.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "Readme.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RuntimeRoot}\*"; DestDir: "{app}\runtime"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\Crysis 2 VR"; Filename: "{app}\Play-Crysis2VR.exe"; WorkingDir: "{app}"
Name: "{group}\Crysis 2 VR (Quest Link)"; Filename: "{app}\Play-Crysis2VR.exe"; Parameters: "Link"; WorkingDir: "{app}"
Name: "{group}\Crysis 2 VR (System OpenXR)"; Filename: "{app}\Play-Crysis2VR.exe"; Parameters: "System"; WorkingDir: "{app}"
Name: "{autodesktop}\Crysis 2 VR"; Filename: "{app}\Play-Crysis2VR.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Play-Crysis2VR.exe"; Description: "Start Crysis 2 VR with Virtual Desktop"; Flags: postinstall nowait skipifsilent unchecked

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
  GameSource: String;
  SourceNeedsSdk, AdjacentSdkChecked: Boolean;
  SdkStatus: TNewStaticText;
  SdkDownloadButton, SdkFileButton, SdkRecheckButton: TNewButton;
  VerifiedSdkPath: String;

function WinFileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function DefaultInstallDir(Param: String): String;
begin
  Result := ExpandConstant('{localappdata}\Programs\Crysis 2 VR');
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
  SourcePage := CreateInputDirPage(wpWelcome, 'Locate your original copy',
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
  Path := AddBackslash(GameSource) + 'Bin64\' + Name;
  Result := FileExists(Path);
  if Result then Result := CompareText(GetSHA256OfFile(Path), Expected) = 0;
end;

#include "engine-checks.iss"
#include "source-checks.iss"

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
    Result := 'This preview requires original Crysis 2 patched to version 1.9.';
    Exit;
  end;

  Path := AddBackslash(GameSource);
  if not FileExists(Path + 'system.cfg') or not FileExists(Path + 'Engine\Engine.pak') or
    not FileExists(Path + 'gamecrysis2\GameData.pak') or not FileExists(Path + 'gamecrysis2\Objects.pak') or
    not FileExists(Path + 'gamecrysis2\Scripts.pak') or not FileExists(Path + 'gamecrysis2\Videos.pak') or
    not FileExists(Path + 'patch\patch1.pak') then
  begin
    Result := 'Some original game files are missing. Verify Crysis 2 before starting Setup again.';
    Exit;
  end;

  Result := VerifyEngineFiles;
  SourceNeedsSdk := Result <> '';
  if SourceNeedsSdk then
    Result := 'Mod SDK 1.1 is missing or differs from the tested build. Install it into the original game folder above, then select Recheck.' +
      ' File to check: Bin64\' + Result;
end;

function ValidateDestination: String;
var
  Target, Marker: String;
begin
  Result := '';
  Target := FullPath(WizardDirValue);
  if not IsLocalDrivePath(Target) or (Length(Target) <= 3) or PathHasReparsePoint(Target) then
    Result := 'Choose a separate folder on a local drive.'
  else if PathIsWithin(Target, GameSource) or PathIsWithin(GameSource, Target) then
    Result := 'Choose a folder outside the original Crysis 2 installation.'
  else
  begin
    Marker := AddBackslash(Target) + '.crysis2vr-profile';
    if not IsEmptyOrMissingDir(Target) and
      (PathHasReparsePoint(Marker) or not FileExists(Marker) or
       (CompareText(GetSHA256OfFile(Marker), '{#ProfileMarkerHash}') <> 0)) then
      Result := 'Choose a new or empty folder for your first installation.';
  end;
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
  if PageId = wpSelectDir then Problem := ValidateDestination;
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
  Path: String;
  Needed, Free, Total, Existing: Int64;
begin
  Result := ValidateSource;
  if Result <> '' then Exit;
  Result := ValidateDestination;
  if Result <> '' then Exit;

  Path := AddBackslash(GameSource);
  Needed := 250 * 1024 * 1024;
  if not FolderBytes(Path + 'Engine', Needed) or not FolderBytes(Path + 'gamecrysis2', Needed) or
    not FolderBytes(Path + 'patch', Needed) or PathHasReparsePoint(Path + 'Bin64') then
  begin
    Result := 'Setup requires local game files. Check the original folders for missing directories or Windows links.';
    Exit;
  end;
  Existing := 0;
  if DirExists(WizardDirValue) and not FolderBytes(WizardDirValue, Existing) then
  begin
    Result := 'Choose a destination without Windows links inside the installation folder.';
    Exit;
  end;
  if not GetSpaceOnDisk64(ExtractFileDrive(WizardDirValue) + '\', Free, Total) or (Free < Needed) then
  begin
    Result := 'The destination needs about 10 GB of free space for the game copy and bundled runtime.';
    Exit;
  end;
  if not WriteGameConfig then Result := 'Setup could not prepare the separate game configuration.';
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'OriginalGameDirectory', GameSource);

end;
