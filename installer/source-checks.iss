procedure CheckSourceArchive(RelativePath, ExpectedHash: String; var Differences: String);
var
  Path: String;
begin
  Path := AddBackslash(GameSource) + RelativePath;
  if PathHasReparsePoint(Path) then Exit;
  try
    if CompareText(GetSHA256OfFile(Path), ExpectedHash) <> 0 then
      Differences := Differences + #13#10 + '  ' + RelativePath;
  except
    Log('Could not compare source archive: ' + RelativePath);
  end;
end;

function SourceOverrides: String;
var
  Root, RelativePath, Key, Value: String;
  Folders, Loaders, Config: TArrayOfString;
  FolderIndex, LoaderIndex, LineIndex, Separator: Integer;
begin
  Result := '';
  Root := AddBackslash(GameSource);
  Folders := ['', 'bin32\', 'Bin64\'];
  Loaders := ['dinput8.dll', 'dxgi.dll', 'd3d9.dll', 'd3d11.dll', 'opengl32.dll', 'ReShade.ini'];
  for FolderIndex := 0 to GetArrayLength(Folders) - 1 do
    for LoaderIndex := 0 to GetArrayLength(Loaders) - 1 do
    begin
      RelativePath := Folders[FolderIndex] + Loaders[LoaderIndex];
      if FileExists(Root + RelativePath) then
        Result := Result + #13#10 + '  ' + RelativePath;
    end;
  if DirExists(Root + 'gamecrysis2\Libs\UI') then
    Result := Result + #13#10 + '  gamecrysis2\Libs\UI';
  if DirExists(Root + 'gamecrysis2\Scripts') then
    Result := Result + #13#10 + '  gamecrysis2\Scripts';

  if PathHasReparsePoint(Root + 'system.cfg') then Exit;
  if not LoadStringsFromFile(Root + 'system.cfg', Config) then Exit;
  for LineIndex := 0 to GetArrayLength(Config) - 1 do
  begin
    Separator := Pos('=', Config[LineIndex]);
    if Separator = 0 then Continue;
    Key := LowerCase(Trim(Copy(Config[LineIndex], 1, Separator - 1)));
    if (Key <> 'sys_game_folder') and (Key <> 'sys_dll_game') then Continue;
    Value := Copy(Config[LineIndex], Separator + 1, Length(Config[LineIndex]));
    Separator := Pos(';', Value);
    if Separator > 0 then Value := Copy(Value, 1, Separator - 1);
    Value := RemoveQuotes(Trim(Value));
    if ((Key = 'sys_game_folder') and (CompareText(Value, 'GameCrysis2') <> 0)) or
       ((Key = 'sys_dll_game') and (CompareText(Value, 'CryGameCrysis2.dll') <> 0)) then
      Result := Result + #13#10 + '  system.cfg (' + Key + ')';
  end;
end;

function SourceContentAdvisory: String;
var
  Differences, Overrides: String;
begin
  // Compare the archives involved in startup and menus with the tested 1.9 source.
  // Other store builds can differ. These fingerprints are advisory only.
  Differences := '';
  CheckSourceArchive('Engine\Engine.pak', 'BD4B8E96258D25F4C4B19BBAC22E6C68EDD286BEC5A6975313CA7C71F59E406C', Differences);
  CheckSourceArchive('gamecrysis2\GameData.pak', '9B641C6BEB033A88FDE8A0EB8BE71F59D6C75405310475C8C8B9A82B801D8A05', Differences);
  CheckSourceArchive('gamecrysis2\Scripts.pak', '5F88B44861D131E397C3D2DE34B65ED0EEA8280BC3883755BFB3909F2E8FC42E', Differences);
  CheckSourceArchive('patch\patch1.pak', '48563156F652898762BDA576F410939A21F5EC05592A6129642AFF7ECBE71D6E', Differences);
  Overrides := SourceOverrides;
  Result := '';
  if Differences <> '' then
    Result := 'Archives that differ from the tested Crysis 2 1.9 copy:' + Differences + #13#10#13#10;
  if Overrides <> '' then
    Result := Result + 'Possible mod files or settings:' + Overrides + #13#10#13#10;
  if Result <> '' then
    Result := Result +
      'Store editions can have legitimate differences. If another mod changed this game folder, choose a clean Crysis 2 folder with Mod SDK 1.1.';
end;
