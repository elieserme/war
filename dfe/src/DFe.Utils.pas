{ Utilitários: JSON, datas ISO 8601, ids, base64, hashes e o selo AES-256-GCM
  dos segredos (certificados, senhas, credenciais da prefeitura). }
unit DFe.Utils;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, DateUtils, fpjson, jsonparser;

type
  { Erro de negócio que vira uma resposta HTTP no formato da ACBr API }
  EApiError = class(Exception)
  private
    FStatus: Integer;
    FCode: string;
    FDetails: TStringList;
  public
    constructor Create(AStatus: Integer; const ACode, AMessage: string);
    destructor Destroy; override;
    function AddDetail(const AMsg: string): EApiError;
    property Status: Integer read FStatus;
    property Code: string read FCode;
    property Details: TStringList read FDetails;
  end;

  { Número com ponto decimal e sem notação científica no JSON gerado }
  TDFeJSONFloat = class(TJSONFloatNumber)
  protected
    function GetAsJSON: TJSONStringType; override;
    function GetAsString: TJSONStringType; override;
  end;

function ApiError(AStatus: Integer; const ACode, AMessage: string): EApiError;

function ParseJSONObject(const S: string): TJSONObject;
function JStr(O: TJSONObject; const Name: string; const Def: string = ''): string;
function JInt(O: TJSONObject; const Name: string; Def: Int64 = 0): Int64;
function JFloat(O: TJSONObject; const Name: string; Def: Double = 0): Double;
function JBool(O: TJSONObject; const Name: string; Def: Boolean = False): Boolean;
function JObj(O: TJSONObject; const Name: string): TJSONObject;
function JArr(O: TJSONObject; const Name: string): TJSONArray;
function JHas(O: TJSONObject; const Name: string): Boolean;
procedure JSetStr(O: TJSONObject; const Name, Value: string);
procedure JSetNullableStr(O: TJSONObject; const Name, Value: string);
procedure JSetDate(O: TJSONObject; const Name, IsoValue: string);
function FloatToJSONText(V: Double): string;

function NowISO: string;
function DateTimeToISO(D: TDateTime): string;
function ISOToDateTime(const S: string; Def: TDateTime = 0): TDateTime;

function NewId(const Prefix: string): string;
function RandomBytes(N: Integer): TBytes;
function RandomToken(NBytes: Integer = 32): string;
function BytesToHex(const B: TBytes): string;
function SHA256Hex(const S: RawByteString): string;
function SHA256Raw(const S: RawByteString): RawByteString;
function ConstantTimeEquals(const A, B: RawByteString): Boolean;

function Base64Encode(const S: RawByteString): string;
function Base64Decode(const S: string): RawByteString;

{ Selo AES-256-GCM com a chave de DFE_SECRET_KEY: 'v1:' + base64(iv|tag|cifra) }
procedure SetSealKey(const Secret: string);
function Seal(const Plain: RawByteString): string;
function Unseal(const Sealed: string): RawByteString;

function OnlyDigits(const S: string): string;
{ CPF ou CNPJ normalizado: dígitos e letras maiúsculas (CNPJ alfanumérico) }
function NormalizeDoc(const S: string): string;
function IsCpfCnpj(const S: string): Boolean;

{ Bibliotecas C (libxml2, OpenSSL) esperam as exceções de FPU mascaradas }
procedure MaskFPUExceptions;
{ Texto vindo do ACBr (fontes em ISO-8859-1) para UTF-8: converte Latin-1,
  desfaz dupla codificação e devolve intacto o que já é UTF-8 válido }
function FixText(const S: string): string;
function ReadFileText(const FileName: string): RawByteString;
procedure WriteFileText(const FileName: string; const Data: RawByteString);

implementation

uses
  base64, ctypes, DFe.OpenSSL, Math;

var
  SealKey: RawByteString = '';
  FS: TFormatSettings;

{ EApiError }

constructor EApiError.Create(AStatus: Integer; const ACode, AMessage: string);
begin
  inherited Create(AMessage);
  FStatus := AStatus;
  FCode := ACode;
  FDetails := TStringList.Create;
end;

destructor EApiError.Destroy;
begin
  FDetails.Free;
  inherited Destroy;
end;

function EApiError.AddDetail(const AMsg: string): EApiError;
begin
  FDetails.Add(AMsg);
  Result := Self;
end;

function ApiError(AStatus: Integer; const ACode, AMessage: string): EApiError;
begin
  Result := EApiError.Create(AStatus, ACode, AMessage);
end;

{ TDFeJSONFloat }

function FloatToJSONText(V: Double): string;
begin
  if (Frac(V) = 0) and (Abs(V) < 1e15) then
    Result := IntToStr(Trunc(V))
  else
    Result := FloatToStrF(V, ffGeneral, 15, 0, FS);
  if Pos('E', UpperCase(Result)) > 0 then
    Result := FormatFloat('0.##########', V, FS);
end;

function TDFeJSONFloat.GetAsJSON: TJSONStringType;
begin
  Result := FloatToJSONText(AsFloat);
end;

function TDFeJSONFloat.GetAsString: TJSONStringType;
begin
  Result := FloatToJSONText(AsFloat);
end;

{ JSON }

function ParseJSONObject(const S: string): TJSONObject;
var
  D: TJSONData;
begin
  if Trim(S) = '' then
    raise ApiError(400, 'invalid_body', 'O corpo da requisição está vazio.');
  try
    D := GetJSON(S, True);
  except
    on E: Exception do
      raise ApiError(400, 'invalid_json', 'JSON inválido: ' + E.Message);
  end;
  if not (D is TJSONObject) then
  begin
    D.Free;
    raise ApiError(400, 'invalid_json', 'O corpo deve ser um objeto JSON.');
  end;
  Result := TJSONObject(D);
end;

function JStr(O: TJSONObject; const Name: string; const Def: string): string;
var
  D: TJSONData;
begin
  Result := Def;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  if D.JSONType in [jtObject, jtArray] then
    Result := D.AsJSON
  else
    Result := D.AsString;
end;

function JInt(O: TJSONObject; const Name: string; Def: Int64): Int64;
var
  D: TJSONData;
begin
  Result := Def;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  case D.JSONType of
    jtNumber: Result := D.AsInt64;
    jtString: Result := StrToInt64Def(D.AsString, Def);
    jtBoolean: Result := Ord(D.AsBoolean);
  end;
end;

function JFloat(O: TJSONObject; const Name: string; Def: Double): Double;
var
  D: TJSONData;
begin
  Result := Def;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  case D.JSONType of
    jtNumber: Result := D.AsFloat;
    jtString: Result := StrToFloatDef(D.AsString, Def, FS);
  end;
end;

function JBool(O: TJSONObject; const Name: string; Def: Boolean): Boolean;
var
  D: TJSONData;
begin
  Result := Def;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  case D.JSONType of
    jtBoolean: Result := D.AsBoolean;
    jtString: Result := SameText(D.AsString, 'true') or (D.AsString = '1');
    jtNumber: Result := D.AsInteger <> 0;
  end;
end;

function JObj(O: TJSONObject; const Name: string): TJSONObject;
var
  D: TJSONData;
begin
  Result := nil;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D <> nil) and (D.JSONType = jtObject) then
    Result := TJSONObject(D);
end;

function JArr(O: TJSONObject; const Name: string): TJSONArray;
var
  D: TJSONData;
begin
  Result := nil;
  if O = nil then Exit;
  D := O.Find(Name);
  if (D <> nil) and (D.JSONType = jtArray) then
    Result := TJSONArray(D);
end;

function JHas(O: TJSONObject; const Name: string): Boolean;
begin
  Result := (O <> nil) and (O.Find(Name) <> nil);
end;

procedure JSetStr(O: TJSONObject; const Name, Value: string);
begin
  O.Strings[Name] := Value;
end;

procedure JSetNullableStr(O: TJSONObject; const Name, Value: string);
begin
  if Value = '' then
    O.Nulls[Name] := True
  else
    O.Strings[Name] := Value;
end;

procedure JSetDate(O: TJSONObject; const Name, IsoValue: string);
begin
  JSetNullableStr(O, Name, IsoValue);
end;

{ Datas }

function DateTimeToISO(D: TDateTime): string;
var
  Offset, H, M: Integer;
  Sign: Char;
begin
  if D = 0 then Exit('');
  Offset := -GetLocalTimeOffset; // minutos a leste de UTC (Brasil sem horário de verão desde 2019)
  if Offset < 0 then
  begin
    Sign := '-';
    Offset := -Offset;
  end
  else
    Sign := '+';
  H := Offset div 60;
  M := Offset mod 60;
  Result := FormatDateTime('yyyy"-"mm"-"dd"T"hh":"nn":"ss', D, FS) +
    Format('%s%.2d:%.2d', [Sign, H, M]);
end;

function NowISO: string;
begin
  Result := DateTimeToISO(Now);
end;

function ISOToDateTime(const S: string; Def: TDateTime): TDateTime;
begin
  if Trim(S) = '' then Exit(Def);
  Result := Def;
  try
    // ISO8601ToDate converte para UTC; voltamos para a hora local
    Result := UniversalTimeToLocal(ISO8601ToDate(S, False));
  except
    try
      Result := ScanDateTime('yyyy-mm-dd', Copy(S, 1, 10));
    except
      Result := Def;
    end;
  end;
end;

{ Aleatórios e hashes }

function RandomBytes(N: Integer): TBytes;
begin
  Result := nil;
  SetLength(Result, N);
  if (N > 0) and (RAND_bytes(@Result[0], N) <> 1) then
    raise Exception.Create('RAND_bytes falhou: ' + OpenSSLLastError);
end;

const
  Base32Alphabet = '0123456789abcdefghjkmnpqrstvwxyz';

function NewId(const Prefix: string): string;
var
  B: TBytes;
  I, Bits, Value: Integer;
  S: string;
begin
  // 6 bytes de tempo (ms) + 10 aleatórios, em base32 (ordenável)
  B := RandomBytes(16);
  Value := 0;
  {$push}{$R-}{$Q-}
  for I := 0 to 5 do
    B[I] := Byte(DateTimeToUnix(Now, False) * 1000 shr ((5 - I) * 8));
  {$pop}
  S := '';
  Bits := 0;
  for I := 0 to High(B) do
  begin
    Value := (Value shl 8) or B[I];
    Inc(Bits, 8);
    while Bits >= 5 do
    begin
      S := S + Base32Alphabet[((Value shr (Bits - 5)) and 31) + 1];
      Dec(Bits, 5);
    end;
  end;
  if Bits > 0 then
    S := S + Base32Alphabet[((Value shl (5 - Bits)) and 31) + 1];
  Result := Prefix + '_' + S;
end;

function BytesToHex(const B: TBytes): string;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to High(B) do
    Result := Result + LowerCase(IntToHex(B[I], 2));
end;

function RandomToken(NBytes: Integer): string;
begin
  Result := BytesToHex(RandomBytes(NBytes));
end;

function SHA256Raw(const S: RawByteString): RawByteString;
var
  Len: cuint;
begin
  Result := '';
  SetLength(Result, 32);
  Len := 32;
  if EVP_Digest(PAnsiChar(S), Length(S), @Result[1], @Len, EVP_sha256, nil) <> 1 then
    raise Exception.Create('SHA-256 falhou: ' + OpenSSLLastError);
end;

function SHA256Hex(const S: RawByteString): string;
var
  R: RawByteString;
  B: TBytes;
begin
  R := SHA256Raw(S);
  B := nil;
  SetLength(B, Length(R));
  Move(R[1], B[0], Length(R));
  Result := BytesToHex(B);
end;

function ConstantTimeEquals(const A, B: RawByteString): Boolean;
begin
  Result := (Length(A) = Length(B)) and ((Length(A) = 0) or
    (CRYPTO_memcmp(PAnsiChar(A), PAnsiChar(B), Length(A)) = 0));
end;

function Base64Encode(const S: RawByteString): string;
begin
  Result := EncodeStringBase64(S);
end;

function Base64Decode(const S: string): RawByteString;
var
  T: string;
  I: Integer;
begin
  T := '';
  for I := 1 to Length(S) do
    if not (S[I] in [#9, #10, #13, ' ']) then
      T := T + S[I];
  T := StringReplace(StringReplace(T, '-', '+', [rfReplaceAll]), '_', '/', [rfReplaceAll]);
  while (Length(T) mod 4) <> 0 do
    T := T + '=';
  Result := DecodeStringBase64(T, True);
end;

{ Selo AES-256-GCM }

procedure SetSealKey(const Secret: string);
begin
  if Length(Secret) < 32 then
    raise Exception.Create('DFE_SECRET_KEY deve ter ao menos 32 caracteres.');
  SealKey := SHA256Raw('dfe-seal-v1:' + Secret);
end;

function Seal(const Plain: RawByteString): string;
var
  Ctx: PEVP_CIPHER_CTX;
  IV, Tag, Cipher: RawByteString;
  OutLen, FinLen: cint;
  B: TBytes;
begin
  if SealKey = '' then
    raise Exception.Create('Chave de selo não configurada.');
  B := RandomBytes(12);
  SetLength(IV, 12);
  Move(B[0], IV[1], 12);
  SetLength(Cipher, Length(Plain) + 16);
  SetLength(Tag, 16);
  Ctx := EVP_CIPHER_CTX_new;
  try
    if (EVP_EncryptInit_ex(Ctx, EVP_aes_256_gcm, nil, nil, nil) <> 1) or
       (EVP_CIPHER_CTX_ctrl(Ctx, EVP_CTRL_GCM_SET_IVLEN, 12, nil) <> 1) or
       (EVP_EncryptInit_ex(Ctx, nil, nil, @SealKey[1], @IV[1]) <> 1) then
      raise Exception.Create('AES-GCM init: ' + OpenSSLLastError);
    OutLen := 0;
    if (Length(Plain) > 0) and
       (EVP_EncryptUpdate(Ctx, @Cipher[1], @OutLen, @Plain[1], Length(Plain)) <> 1) then
      raise Exception.Create('AES-GCM update: ' + OpenSSLLastError);
    FinLen := 0;
    if EVP_EncryptFinal_ex(Ctx, @Cipher[OutLen + 1], @FinLen) <> 1 then
      raise Exception.Create('AES-GCM final: ' + OpenSSLLastError);
    SetLength(Cipher, OutLen + FinLen);
    if EVP_CIPHER_CTX_ctrl(Ctx, EVP_CTRL_GCM_GET_TAG, 16, @Tag[1]) <> 1 then
      raise Exception.Create('AES-GCM tag: ' + OpenSSLLastError);
  finally
    EVP_CIPHER_CTX_free(Ctx);
  end;
  Result := 'v1:' + Base64Encode(IV + Tag + Cipher);
end;

function Unseal(const Sealed: string): RawByteString;
var
  Raw, IV, Tag, Cipher: RawByteString;
  Ctx: PEVP_CIPHER_CTX;
  OutLen, FinLen: cint;
begin
  Result := '';
  if Sealed = '' then Exit;
  if Copy(Sealed, 1, 3) <> 'v1:' then
    raise Exception.Create('Formato de selo desconhecido.');
  Raw := Base64Decode(Copy(Sealed, 4, MaxInt));
  if Length(Raw) < 28 then
    raise Exception.Create('Selo truncado.');
  IV := Copy(Raw, 1, 12);
  Tag := Copy(Raw, 13, 16);
  Cipher := Copy(Raw, 29, MaxInt);
  SetLength(Result, Length(Cipher) + 16);
  Ctx := EVP_CIPHER_CTX_new;
  try
    if (EVP_DecryptInit_ex(Ctx, EVP_aes_256_gcm, nil, nil, nil) <> 1) or
       (EVP_CIPHER_CTX_ctrl(Ctx, EVP_CTRL_GCM_SET_IVLEN, 12, nil) <> 1) or
       (EVP_DecryptInit_ex(Ctx, nil, nil, @SealKey[1], @IV[1]) <> 1) then
      raise Exception.Create('AES-GCM init: ' + OpenSSLLastError);
    OutLen := 0;
    if (Length(Cipher) > 0) and
       (EVP_DecryptUpdate(Ctx, @Result[1], @OutLen, @Cipher[1], Length(Cipher)) <> 1) then
      raise Exception.Create('AES-GCM update: ' + OpenSSLLastError);
    if EVP_CIPHER_CTX_ctrl(Ctx, EVP_CTRL_GCM_SET_TAG, 16, @Tag[1]) <> 1 then
      raise Exception.Create('AES-GCM tag: ' + OpenSSLLastError);
    FinLen := 0;
    if EVP_DecryptFinal_ex(Ctx, @Result[OutLen + 1], @FinLen) <> 1 then
    begin
      ERR_clear_error;
      raise Exception.Create('Selo inválido (DFE_SECRET_KEY mudou?).');
    end;
    SetLength(Result, OutLen + FinLen);
  finally
    EVP_CIPHER_CTX_free(Ctx);
  end;
end;

{ Documentos }

function OnlyDigits(const S: string): string;
var
  C: Char;
begin
  Result := '';
  for C in S do
    if C in ['0'..'9'] then
      Result := Result + C;
end;

function NormalizeDoc(const S: string): string;
var
  C: Char;
begin
  Result := '';
  for C in UpperCase(S) do
    if C in ['0'..'9', 'A'..'Z'] then
      Result := Result + C;
end;

function IsCpfCnpj(const S: string): Boolean;
var
  C: Char;
begin
  Result := False;
  if Length(S) = 11 then
  begin
    for C in S do
      if not (C in ['0'..'9']) then Exit;
    Exit(True);
  end;
  if Length(S) <> 14 then Exit;
  for C in Copy(S, 1, 12) do
    if not (C in ['0'..'9', 'A'..'Z']) then Exit;
  Result := (S[13] in ['0'..'9']) and (S[14] in ['0'..'9']);
end;

procedure MaskFPUExceptions;
begin
  SetExceptionMask([exInvalidOp, exDenormalized, exZeroDivide, exOverflow, exUnderflow, exPrecision]);
end;

function ReadFileText(const FileName: string): RawByteString;
var
  F: TFileStream;
begin
  Result := '';
  F := TFileStream.Create(FileName, fmOpenRead or fmShareDenyNone);
  try
    SetLength(Result, F.Size);
    if F.Size > 0 then
      F.ReadBuffer(Result[1], F.Size);
  finally
    F.Free;
  end;
end;

procedure WriteFileText(const FileName: string; const Data: RawByteString);
var
  F: TFileStream;
begin
  F := TFileStream.Create(FileName, fmCreate);
  try
    if Length(Data) > 0 then
      F.WriteBuffer(Data[1], Length(Data));
  finally
    F.Free;
  end;
end;

function ValidUTF8(const S: RawByteString): Boolean;
var
  I, N, K: Integer;
  C: Byte;
begin
  Result := False;
  I := 1;
  N := Length(S);
  while I <= N do
  begin
    C := Byte(S[I]);
    if C < $80 then K := 0
    else if (C and $E0) = $C0 then K := 1
    else if (C and $F0) = $E0 then K := 2
    else if (C and $F8) = $F0 then K := 3
    else Exit;
    if I + K > N then Exit;
    while K > 0 do
    begin
      Inc(I);
      if (Byte(S[I]) and $C0) <> $80 then Exit;
      Dec(K);
    end;
    Inc(I);
  end;
  Result := True;
end;

function Latin1ToUTF8Bytes(const S: RawByteString): RawByteString;
var
  I: Integer;
  C: Byte;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    C := Byte(S[I]);
    if C < $80 then
      Result := Result + Chr(C)
    else
      Result := Result + Chr($C0 or (C shr 6)) + Chr($80 or (C and $3F));
  end;
end;

function FixText(const S: string): string;
var
  R, O: RawByteString;
  I, N: Integer;
begin
  R := RawByteString(S);
  SetCodePage(R, CP_UTF8, False);
  if not ValidUTF8(R) then
    R := Latin1ToUTF8Bytes(R);
  // acento codificado duas vezes: C3 83|82 + C2 xx  ->  C3|C2 xx
  O := '';
  I := 1;
  N := Length(R);
  while I <= N do
  begin
    if (I + 3 <= N) and (Byte(R[I]) = $C3) and ((Byte(R[I + 1]) = $83) or (Byte(R[I + 1]) = $82)) and
      (Byte(R[I + 2]) = $C2) and (Byte(R[I + 3]) >= $80) and (Byte(R[I + 3]) <= $BF) then
    begin
      O := O + Chr($C0 or (Byte(R[I + 1]) and $03)) + R[I + 3];
      Inc(I, 4);
    end
    else
    begin
      O := O + R[I];
      Inc(I);
    end;
  end;
  SetCodePage(O, CP_UTF8, False);
  Result := O;
end;


initialization
  FS := DefaultFormatSettings;
  FS.DecimalSeparator := '.';
  FS.ThousandSeparator := #0;
  SetJSONInstanceType(jitNumberFloat, TDFeJSONFloat);

end.
