{ UUID version 7 (RFC 9562), the ids the app gives to what it creates offline (docs/12 §3.4): the
  48-bit Unix time in milliseconds, then 12 bits that count up inside the same millisecond (so the
  ids made by this app sort in the order they were made) and 62 random bits from the Windows CSPRNG.
  The API takes only v7 ids (02 §8.2). }
unit uUuid;

{$mode objfpc}{$H+}

interface

type
  TUuidBytes = array[0..15] of Byte;

{ A new UUIDv7, in the canonical lowercase form (8-4-4-4-12). }
function NewUuidV7: string;
{ The bytes of a v7 for a given time in ms (for the tests); Counter is the 12 bits after the time. }
function UuidV7Bytes(UnixMs: Int64; Counter: Word): TUuidBytes;
function UuidToString(const B: TUuidBytes): string;
{ True for the canonical form of a version 7, variant 10 UUID. }
function IsUuidV7(const S: string): Boolean;
{ The Unix time in ms of a v7 id. }
function UuidV7Time(const S: string): Int64;

implementation

uses
  Windows, SysUtils, SyncObjs;

const
  BCRYPT_USE_SYSTEM_PREFERRED_RNG = 2;

function BCryptGenRandom(hAlgorithm: Pointer; pbBuffer: PByte; cbBuffer: ULONG; dwFlags: ULONG): LONG; stdcall; external 'bcrypt.dll';

var
  Lock: TCriticalSection;
  LastMs: Int64 = -1;
  LastCounter: Word;

procedure RandomBytes(var Buffer; Size: Integer);
begin
  if BCryptGenRandom(nil, @Buffer, Size, BCRYPT_USE_SYSTEM_PREFERRED_RNG) <> 0 then
    raise Exception.Create('O gerador aleatório do Windows falhou.');
end;

function NowUnixMs: Int64;
var
  FileTime: TFileTime;
begin
  GetSystemTimeAsFileTime(FileTime);
  // 100 ns since 1601-01-01 → ms since 1970-01-01
  Result := ((Int64(FileTime.dwHighDateTime) shl 32 or FileTime.dwLowDateTime) - 116444736000000000) div 10000;
end;

function UuidV7Bytes(UnixMs: Int64; Counter: Word): TUuidBytes;
var
  I: Integer;
begin
  RandomBytes(Result, SizeOf(Result));
  for I := 0 to 5 do
    Result[I] := Byte(UnixMs shr (8 * (5 - I)));
  Result[6] := $70 or Byte((Counter shr 8) and $0F);
  Result[7] := Byte(Counter);
  Result[8] := $80 or (Result[8] and $3F);
end;

function UuidToString(const B: TUuidBytes): string;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to 15 do
  begin
    if I in [4, 6, 8, 10] then
      Result := Result + '-';
    Result := Result + LowerCase(IntToHex(B[I], 2));
  end;
end;

function NewUuidV7: string;
var
  Ms: Int64;
  Counter: Word;
begin
  Lock.Enter;
  try
    Ms := NowUnixMs;
    if Ms <= LastMs then
    begin
      // The same millisecond (or the clock went back): the next count, and past 4095 the next ms
      Ms := LastMs;
      Counter := LastCounter + 1;
      if Counter > $FFF then
      begin
        Inc(Ms);
        Counter := 0;
      end;
    end
    else
    begin
      RandomBytes(Counter, SizeOf(Counter));
      Counter := Counter and $7FF; // room to count up inside the millisecond
    end;
    LastMs := Ms;
    LastCounter := Counter;
  finally
    Lock.Leave;
  end;
  Result := UuidToString(UuidV7Bytes(Ms, Counter));
end;

function IsUuidV7(const S: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  if Length(S) <> 36 then
    Exit;
  for I := 1 to 36 do
    if I in [9, 14, 19, 24] then
    begin
      if S[I] <> '-' then
        Exit;
    end
    else if not (S[I] in ['0'..'9', 'a'..'f']) then
      Exit;
  Result := (S[15] = '7') and (S[20] in ['8', '9', 'a', 'b']);
end;

function UuidV7Time(const S: string): Int64;
begin
  Result := StrToInt64('$' + Copy(S, 1, 8) + Copy(S, 10, 4));
end;

initialization
  Lock := TCriticalSection.Create;

finalization
  Lock.Free;

end.
