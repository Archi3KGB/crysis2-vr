type
  TPayloadFile = record
    RelativePath, Hash: String;
    Size: Int64;
    CopyRequired: Boolean;
  end;

var
  Payload: array of TPayloadFile;
  UpdatePlanReady: Boolean;

procedure AddPayloadFile(Index: Integer; RelativePath, Hash: String; Size: Int64);
begin
  Payload[Index].RelativePath := RelativePath;
  Payload[Index].Hash := Hash;
  Payload[Index].Size := Size;
end;

#include PayloadManifest

function InstallOriginalGame: Boolean;
begin
  Result := not ReuseInstalledGame;
end;

function ShouldInstallPayload(Index: Integer): Boolean;
begin
  Result := True;
  if ReuseInstalledGame and UpdatePlanReady then
    Result := Payload[Index].CopyRequired;
end;

function PreparePayloadUpdate(Target: String): Int64;
var
  Index, Changed: Integer;
  ExistingSize, CopyBytes: Int64;
  Path: String;
begin
  Changed := 0;
  CopyBytes := 0;
  { Allow for installer bookkeeping and the replacement of existing files. }
  Result := 16 * 1024 * 1024;
  for Index := 0 to GetArrayLength(Payload) - 1 do
  begin
    Path := AddBackslash(Target) + Payload[Index].RelativePath;
    ExistingSize := 0;
    Payload[Index].CopyRequired := True;
    if FileSize64(Path, ExistingSize) and (ExistingSize = Payload[Index].Size) then
      try
        Payload[Index].CopyRequired := CompareText(GetSHA256OfFile(Path), Payload[Index].Hash) <> 0;
      except
        Log('Could not read the installed file for comparison: ' + Path);
      end;
    if Payload[Index].CopyRequired then
    begin
      Changed := Changed + 1;
      CopyBytes := CopyBytes + Payload[Index].Size;
      Result := Result + Payload[Index].Size + ExistingSize;
    end;
  end;
  UpdatePlanReady := True;
  Log('Keeping the existing game and SDK files. Mod update will copy ' + IntToStr(Changed) +
    ' of ' + IntToStr(GetArrayLength(Payload)) + ' bundled files (' + IntToStr(CopyBytes) +
    ' bytes). Required free space: ' + IntToStr(Result) + ' bytes.');
end;
