{ SHA-256 and Ed25519 for the updates (docs/12 §11), from the OpenSSL 3 the app already ships
  (libcrypto-3.dll), so no other library comes in: the manifest of a release is signed with the
  Ed25519 key of the publisher, and the installer it points to is checked by its SHA-256. Signing
  is here only for the tests; the releases are signed by tools/release.mjs. }
unit uSignature;

{$mode objfpc}{$H+}
{$modeswitch nestedprocvars}

interface

uses
  SysUtils;

type
  ESignature = class(Exception);

{ The SHA-256 of a file or of bytes, in lowercase hex. }
function FileSha256(const FileName: string): string;
function Sha256Hex(const Data: RawByteString): string;
{ True when Signature (64 bytes) is the Ed25519 signature of Data by PublicKey (32 bytes). }
function VerifyEd25519(const Data, Signature, PublicKey: RawByteString): Boolean;
{ The signature of Data by the private key Seed (32 bytes), and its public key (for the tests). }
function SignEd25519(const Data, Seed: RawByteString): RawByteString;
function PublicKeyOf(const Seed: RawByteString): RawByteString;
function HexToBytes(const Hex: string): RawByteString;

implementation

uses
  Classes, Windows;

const
  CryptoDll = {$IFDEF WIN64}'libcrypto-3-x64.dll'{$ELSE}'libcrypto-3.dll'{$ENDIF};
  NID_ED25519 = 1087;

type
  TSize = PtrUInt;
  PSize = ^TSize;
  TNewRawKey = function(KeyType: Integer; Engine: Pointer; Key: PByte; KeyLen: TSize): Pointer; cdecl;
  TGetRawKey = function(Key: Pointer; Data: PByte; Len: PSize): Integer; cdecl;
  TFreeKey = procedure(Key: Pointer); cdecl;
  TNewCtx = function: Pointer; cdecl;
  TFreeCtx = procedure(Ctx: Pointer); cdecl;
  TDigestSignInit = function(Ctx: Pointer; PCtx: PPointer; Md: Pointer; Engine: Pointer; Key: Pointer): Integer; cdecl;
  TDigestVerify = function(Ctx: Pointer; Sig: PByte; SigLen: TSize; Tbs: PByte; TbsLen: TSize): Integer; cdecl;
  TDigestSign = function(Ctx: Pointer; Sig: PByte; SigLen: PSize; Tbs: PByte; TbsLen: TSize): Integer; cdecl;
  TGetMd = function: Pointer; cdecl;
  TDigestInit = function(Ctx: Pointer; Md: Pointer; Engine: Pointer): Integer; cdecl;
  TDigestUpdate = function(Ctx: Pointer; Data: Pointer; Count: TSize): Integer; cdecl;
  TDigestFinal = function(Ctx: Pointer; Md: PByte; Size: PCardinal): Integer; cdecl;

var
  Lib: HMODULE = 0;
  NewPublic, NewPrivate: TNewRawKey;
  GetPublic: TGetRawKey;
  FreeKey: TFreeKey;
  NewCtx: TNewCtx;
  FreeCtx: TFreeCtx;
  VerifyInit, SignInit: TDigestSignInit;
  DigestVerify: TDigestVerify;
  DigestSign: TDigestSign;
  Sha256: TGetMd;
  DigestInit: TDigestInit;
  DigestUpdate: TDigestUpdate;
  DigestFinal: TDigestFinal;

procedure Load;

  function Find(const Name: string): Pointer;
  begin
    Result := GetProcAddress(Lib, PChar(Name));
    if Result = nil then
      raise ESignature.CreateFmt('A função %s não está em %s.', [Name, CryptoDll]);
  end;

begin
  if Lib <> 0 then
    Exit;
  // SetupNativeLibs (uLibs) already pointed the loader to the folder of the DLLs
  Lib := LoadLibrary(CryptoDll);
  if Lib = 0 then
    raise ESignature.CreateFmt('%s não foi encontrada.', [CryptoDll]);
  NewPublic := TNewRawKey(Find('EVP_PKEY_new_raw_public_key'));
  NewPrivate := TNewRawKey(Find('EVP_PKEY_new_raw_private_key'));
  GetPublic := TGetRawKey(Find('EVP_PKEY_get_raw_public_key'));
  FreeKey := TFreeKey(Find('EVP_PKEY_free'));
  NewCtx := TNewCtx(Find('EVP_MD_CTX_new'));
  FreeCtx := TFreeCtx(Find('EVP_MD_CTX_free'));
  VerifyInit := TDigestSignInit(Find('EVP_DigestVerifyInit'));
  SignInit := TDigestSignInit(Find('EVP_DigestSignInit'));
  DigestVerify := TDigestVerify(Find('EVP_DigestVerify'));
  DigestSign := TDigestSign(Find('EVP_DigestSign'));
  Sha256 := TGetMd(Find('EVP_sha256'));
  DigestInit := TDigestInit(Find('EVP_DigestInit_ex'));
  DigestUpdate := TDigestUpdate(Find('EVP_DigestUpdate'));
  DigestFinal := TDigestFinal(Find('EVP_DigestFinal_ex'));
end;

function HexOf(const Bytes: RawByteString): string;
var
  I: Integer;
begin
  Result := '';
  for I := 1 to Length(Bytes) do
    Result := Result + LowerCase(IntToHex(Ord(Bytes[I]), 2));
end;

function HexToBytes(const Hex: string): RawByteString;
var
  I: Integer;
begin
  Result := '';
  SetLength(Result, Length(Hex) div 2);
  for I := 1 to Length(Result) do
    Result[I] := AnsiChar(StrToInt('$' + Copy(Hex, I * 2 - 1, 2)));
end;

function Bytes(const Data: RawByteString): PByte;
const
  Empty: Byte = 0;
begin
  // OpenSSL takes a valid pointer even for no bytes
  if Data = '' then
    Result := @Empty
  else
    Result := PByte(PAnsiChar(Data));
end;

type
  TFeed = procedure(Ctx: Pointer) is nested;

function Digest(Feed: TFeed): string;
var
  Ctx: Pointer;
  Md: array[0..63] of Byte;
  Size: Cardinal;
  Raw: RawByteString;
begin
  Load;
  Ctx := NewCtx();
  try
    if DigestInit(Ctx, Sha256(), nil) <> 1 then
      raise ESignature.Create('SHA-256 indisponível.');
    Feed(Ctx);
    Size := 0;
    if DigestFinal(Ctx, @Md[0], @Size) <> 1 then
      raise ESignature.Create('SHA-256 falhou.');
    Raw := '';
    SetLength(Raw, Size);
    Move(Md[0], Raw[1], Size);
    Result := HexOf(Raw);
  finally
    FreeCtx(Ctx);
  end;
end;

function Sha256Hex(const Data: RawByteString): string;

  procedure Feed(Ctx: Pointer);
  begin
    if Data <> '' then
      DigestUpdate(Ctx, PAnsiChar(Data), Length(Data));
  end;

begin
  Result := Digest(@Feed);
end;

function FileSha256(const FileName: string): string;
var
  Stream: TFileStream;

  procedure Feed(Ctx: Pointer);
  var
    Buffer: array[0..65535] of Byte;
    N: Integer;
  begin
    repeat
      N := Stream.Read(Buffer, SizeOf(Buffer));
      if N > 0 then
        DigestUpdate(Ctx, @Buffer[0], N);
    until N <= 0;
  end;

begin
  Stream := TFileStream.Create(FileName, fmOpenRead or fmShareDenyWrite);
  try
    Result := Digest(@Feed);
  finally
    Stream.Free;
  end;
end;

function VerifyEd25519(const Data, Signature, PublicKey: RawByteString): Boolean;
var
  Key, Ctx: Pointer;
begin
  Load;
  if (Length(Signature) <> 64) or (Length(PublicKey) <> 32) then
    Exit(False);
  Key := NewPublic(NID_ED25519, nil, Bytes(PublicKey), 32);
  if Key = nil then
    Exit(False);
  Ctx := NewCtx();
  try
    Result := (VerifyInit(Ctx, nil, nil, nil, Key) = 1) and
      (DigestVerify(Ctx, Bytes(Signature), 64, Bytes(Data), Length(Data)) = 1);
  finally
    FreeCtx(Ctx);
    FreeKey(Key);
  end;
end;

function SignEd25519(const Data, Seed: RawByteString): RawByteString;
var
  Key, Ctx: Pointer;
  Size: TSize;
begin
  Load;
  Key := NewPrivate(NID_ED25519, nil, Bytes(Seed), Length(Seed));
  if Key = nil then
    raise ESignature.Create('Chave Ed25519 inválida.');
  Ctx := NewCtx();
  try
    Result := '';
    SetLength(Result, 64);
    Size := 64;
    if (SignInit(Ctx, nil, nil, nil, Key) <> 1) or
      (DigestSign(Ctx, Bytes(Result), @Size, Bytes(Data), Length(Data)) <> 1) then
      raise ESignature.Create('A assinatura Ed25519 falhou.');
  finally
    FreeCtx(Ctx);
    FreeKey(Key);
  end;
end;

function PublicKeyOf(const Seed: RawByteString): RawByteString;
var
  Key: Pointer;
  Size: TSize;
begin
  Load;
  Key := NewPrivate(NID_ED25519, nil, Bytes(Seed), Length(Seed));
  if Key = nil then
    raise ESignature.Create('Chave Ed25519 inválida.');
  try
    Result := '';
    SetLength(Result, 32);
    Size := 32;
    if GetPublic(Key, Bytes(Result), @Size) <> 1 then
      raise ESignature.Create('A chave pública não saiu.');
  finally
    FreeKey(Key);
  end;
end;

finalization
  if Lib <> 0 then
    FreeLibrary(Lib);

end.
