{ Log em JSON, uma linha por evento, em stdout (o Docker guarda). }
unit DFe.Log;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson;

type
  TLogLevel = (llDebug, llInfo, llWarn, llError);

procedure SetLogLevel(const S: string);
{ Manda o log para stderr: comandos cuja saída é o stdout (dfe openapi, dfe routes) }
procedure LogToStdErr;
procedure Log(Level: TLogLevel; const Msg: string; const Fields: array of const);
procedure LogDebug(const Msg: string; const Fields: array of const);
procedure LogInfo(const Msg: string; const Fields: array of const);
procedure LogWarn(const Msg: string; const Fields: array of const);
procedure LogError(const Msg: string; const Fields: array of const);

implementation

uses
  DFe.Utils;

var
  MinLevel: TLogLevel = llInfo;
  UseStdErr: Boolean = False;
  LogLock: TRTLCriticalSection;

const
  LevelNames: array[TLogLevel] of string = ('debug', 'info', 'warn', 'error');

procedure LogToStdErr;
begin
  UseStdErr := True;
end;

procedure SetLogLevel(const S: string);
var
  L: TLogLevel;
begin
  for L := Low(TLogLevel) to High(TLogLevel) do
    if SameText(LevelNames[L], S) then
      MinLevel := L;
end;

procedure Log(Level: TLogLevel; const Msg: string; const Fields: array of const);
var
  O: TJSONObject;
  I: Integer;
  Key: string;
  Line: string;
begin
  if Level < MinLevel then Exit;
  O := TJSONObject.Create;
  try
    O.Strings['time'] := NowISO;
    O.Strings['level'] := LevelNames[Level];
    O.Strings['msg'] := Msg;
    I := 0;
    while I + 1 <= High(Fields) do
    begin
      Key := '';
      case Fields[I].VType of
        vtAnsiString: Key := AnsiString(Fields[I].VAnsiString);
        vtString: Key := Fields[I].VString^;
        vtChar: Key := Fields[I].VChar;
      end;
      if Key <> '' then
        case Fields[I + 1].VType of
          vtInteger: O.Integers[Key] := Fields[I + 1].VInteger;
          vtInt64: O.Int64s[Key] := Fields[I + 1].VInt64^;
          vtBoolean: O.Booleans[Key] := Fields[I + 1].VBoolean;
          vtExtended: O.Floats[Key] := Fields[I + 1].VExtended^;
          vtAnsiString: O.Strings[Key] := FixText(AnsiString(Fields[I + 1].VAnsiString));
          vtString: O.Strings[Key] := FixText(Fields[I + 1].VString^);
          vtChar: O.Strings[Key] := Fields[I + 1].VChar;
          vtUnicodeString: O.Strings[Key] := UnicodeString(Fields[I + 1].VUnicodeString);
          vtPChar: O.Strings[Key] := string(Fields[I + 1].VPChar);
        end;
      Inc(I, 2);
    end;
    Line := O.AsJSON;
  finally
    O.Free;
  end;
  EnterCriticalSection(LogLock);
  try
    if UseStdErr then
      WriteLn(StdErr, Line)
    else
    begin
      WriteLn(Line);
      Flush(Output);
    end;
  finally
    LeaveCriticalSection(LogLock);
  end;
end;

procedure LogDebug(const Msg: string; const Fields: array of const);
begin
  Log(llDebug, Msg, Fields);
end;

procedure LogInfo(const Msg: string; const Fields: array of const);
begin
  Log(llInfo, Msg, Fields);
end;

procedure LogWarn(const Msg: string; const Fields: array of const);
begin
  Log(llWarn, Msg, Fields);
end;

procedure LogError(const Msg: string; const Fields: array of const);
begin
  Log(llError, Msg, Fields);
end;

initialization
  InitCriticalSection(LogLock);

finalization
  DoneCriticalSection(LogLock);
end.
