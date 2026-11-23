{ Secrets on the disk (docs/12 §1): the refresh token is kept sealed by the DPAPI of Windows
  (CryptProtectData), so only the same Windows user on the same machine opens it. The sealed bytes
  are stored as base64. }
unit uDpapi;

{$mode objfpc}{$H+}

interface

{ The sealed text, in base64. }
function Seal(const Plain: string): string;
{ The text of Seal; raises when it was sealed by another user or machine, or is not valid. }
function Unseal(const Sealed: string): string;

implementation

uses
  Windows, SysUtils, base64;

type
  TDataBlob = record
    cbData: DWORD;
    pbData: PByte;
  end;
  PDataBlob = ^TDataBlob;

const
  CRYPTPROTECT_UI_FORBIDDEN = 1;
  // Extra entropy: another app of the same user cannot open the secret with a plain CryptUnprotectData
  Entropy: AnsiString = 'decisao.net desktop 1';

function CryptProtectData(pDataIn: PDataBlob; szDataDescr: PWideChar; pOptionalEntropy: PDataBlob;
  pvReserved: Pointer; pPromptStruct: Pointer; dwFlags: DWORD; pDataOut: PDataBlob): BOOL; stdcall; external 'crypt32.dll';
function CryptUnprotectData(pDataIn: PDataBlob; ppszDataDescr: PPWideChar; pOptionalEntropy: PDataBlob;
  pvReserved: Pointer; pPromptStruct: Pointer; dwFlags: DWORD; pDataOut: PDataBlob): BOOL; stdcall; external 'crypt32.dll';

function Blob(const Data: RawByteString): TDataBlob;
begin
  Result.cbData := Length(Data);
  if Data = '' then
    Result.pbData := nil
  else
    Result.pbData := PByte(@Data[1]);
end;

function Bytes(const Data: TDataBlob): RawByteString;
begin
  SetLength(Result, Data.cbData);
  if Data.cbData > 0 then
    Move(Data.pbData^, Result[1], Data.cbData);
end;

function Seal(const Plain: string): string;
var
  Input, Salt, Output: TDataBlob;
  Raw: RawByteString;
begin
  // Nothing to keep (DPAPI refuses an empty blob)
  if Plain = '' then
    Exit('');
  Raw := Plain;
  Input := Blob(Raw);
  Salt := Blob(Entropy);
  if not CryptProtectData(@Input, nil, @Salt, nil, nil, CRYPTPROTECT_UI_FORBIDDEN, @Output) then
    RaiseLastOSError;
  try
    Result := EncodeStringBase64(Bytes(Output));
  finally
    LocalFree(HLOCAL(Output.pbData));
  end;
end;

function Unseal(const Sealed: string): string;
var
  Input, Salt, Output: TDataBlob;
  Raw: RawByteString;
begin
  if Sealed = '' then
    Exit('');
  Raw := DecodeStringBase64(Sealed);
  Input := Blob(Raw);
  Salt := Blob(Entropy);
  if not CryptUnprotectData(@Input, nil, @Salt, nil, nil, CRYPTPROTECT_UI_FORBIDDEN, @Output) then
    raise Exception.Create('O segredo guardado não pôde ser aberto por este usuário.');
  try
    Result := Bytes(Output);
  finally
    LocalFree(HLOCAL(Output.pbData));
  end;
end;

end.
