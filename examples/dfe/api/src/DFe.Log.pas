unit DFe.Log;
{ Minimal structured JSON logger (one line per event) with request correlation. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, SyncObjs, fpjson, DFe.Types;

type
  TLogLevel = (llDebug, llInfo, llWarn, llError);

threadvar
  CurrentRequestId: string;

procedure ConfigureLog(const ALevel: string);
procedure LogDebug(const AMessage: string; const AFields: string = '');
procedure LogInfo(const AMessage: string; const AFields: string = '');
procedure LogWarn(const AMessage: string; const AFields: string = '');
procedure LogError(const AMessage: string; const AFields: string = '');
procedure LogException(const AContext: string; E: Exception);

implementation

var
  GLock: TCriticalSection;
  GMinLevel: TLogLevel;

function LevelName(const ALevel: TLogLevel): string;
begin
  case ALevel of
    llDebug: Result := 'debug';
    llInfo:  Result := 'info';
    llWarn:  Result := 'warn';
    llError: Result := 'error';
  else
    Result := 'info';
  end;
end;

procedure ConfigureLog(const ALevel: string);
var
  L: string;
begin
  L := LowerCase(Trim(ALevel));
  if L = 'debug' then GMinLevel := llDebug
  else if (L = 'warn') or (L = 'warning') then GMinLevel := llWarn
  else if L = 'error' then GMinLevel := llError
  else GMinLevel := llInfo;
end;

procedure WriteLog(const ALevel: TLogLevel; const AMessage, AFields: string);
var
  Root: TJSONObject;
  D: TJSONData;
  Line: string;
begin
  if Ord(ALevel) < Ord(GMinLevel) then Exit;
  if GLock = nil then Exit;

  GLock.Enter;
  try
    Root := TJSONObject.Create;
    try
      Root.Add('ts', NowIso);
      Root.Add('level', LevelName(ALevel));
      Root.Add('msg', AMessage);
      if CurrentRequestId <> '' then
        Root.Add('request_id', CurrentRequestId);
      if AFields <> '' then
      begin
        try
          D := GetJSON(AFields);
          Root.Add('fields', D);
        except
          Root.Add('fields', AFields);
        end;
      end;
      Line := Root.AsJSON;
    finally
      Root.Free;
    end;
    WriteLn(Line);
    Flush(Output);
  finally
    GLock.Leave;
  end;
end;

procedure LogDebug(const AMessage: string; const AFields: string);
begin
  WriteLog(llDebug, AMessage, AFields);
end;

procedure LogInfo(const AMessage: string; const AFields: string);
begin
  WriteLog(llInfo, AMessage, AFields);
end;

procedure LogWarn(const AMessage: string; const AFields: string);
begin
  WriteLog(llWarn, AMessage, AFields);
end;

procedure LogError(const AMessage: string; const AFields: string);
begin
  WriteLog(llError, AMessage, AFields);
end;

procedure LogException(const AContext: string; E: Exception);
var
  F: TJSONObject;
  S: string;
begin
  F := TJSONObject.Create;
  try
    F.Add('exception', E.ClassName);
    F.Add('error', E.Message);
    S := F.AsJSON;
  finally
    F.Free;
  end;
  LogError(AContext, S);
end;

initialization
  GLock := TCriticalSection.Create;
  GMinLevel := llInfo;

finalization
  GLock.Free;

end.
