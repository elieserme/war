unit DFe.Types;
{ Core domain types, errors, validation and JSON/XML helpers shared by the API. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, DateUtils, StrUtils, fpjson, jsonparser, md5;

const
  DFE_API_VERSION = '1.0.0';
  NFSE_NAMESPACE  = 'http://www.abrasf.org.br/nfse.xsd';
  NFE_NAMESPACE   = 'http://www.portalfiscal.inf.br/nfe';

type
  TDFeKind = (dkNFe, dkNFSe);

  TDocStatus = (dsProcessing, dsAuthorized, dsRejected, dsCancelled, dsError);

  TBackendKind = (bkMock, bkACBr);

  { Raised by any layer to produce a well-formed API error. }
  EDFeError = class(Exception)
  private
    FStatus: Integer;
    FCode: string;
    FDetails: string;
  public
    constructor Create(const AStatus: Integer; const ACode, AMessage: string;
      const ADetails: string = '');
    property Status: Integer read FStatus;
    property Code: string read FCode;
    property Details: string read FDetails;
  end;

  TIssueResult = record
    Success: Boolean;
    Replayed: Boolean;
    Status: TDocStatus;
    Chave: string;
    Numero: string;
    Serie: string;
    Cnpj: string;
    Protocolo: string;
    Recibo: string;
    CodigoVerificacao: string;
    Link: string;
    CStat: Integer;
    XMotivo: string;
    Ambiente: string;
    XmlSent: string;
    XmlResult: string;
  end;

  TServiceStatus = record
    Online: Boolean;
    UF: string;
    Ambiente: string;
    Versao: string;
    CStat: Integer;
    XMotivo: string;
    Tempo: Integer;
  end;

  TDocument = record
    Id: Int64;
    Kind: TDFeKind;
    Chave: string;
    Numero: string;
    Serie: string;
    Cnpj: string;
    Status: TDocStatus;
    CStat: Integer;
    XMotivo: string;
    Protocolo: string;
    CodigoVerificacao: string;
    Link: string;
    Ambiente: string;
    Backend: string;
    RequestId: string;
    IdempotencyKey: string;
    PayloadHash: string;
    CreatedAt: string;
    UpdatedAt: string;
  end;

  TDocumentArray = array of TDocument;

  TDFeAddress = record
    Street: string;
    Number: string;
    Complement: string;
    District: string;
    CityCode: string;
    City: string;
    State: string;
    ZipCode: string;
    CountryCode: Integer;
  end;

  TDFeParty = record
    Cnpj: string;
    Cpf: string;
    Im: string;
    Name: string;
    TradeName: string;
    Email: string;
    Phone: string;
    Address: TDFeAddress;
  end;

  TRpsValues = record
    Service: Currency;
    Deductions: Currency;
    Pis: Currency;
    Cofins: Currency;
    Inss: Currency;
    Ir: Currency;
    Csll: Currency;
    OtherWithholdings: Currency;
    UnconditionalDiscount: Currency;
    ConditionalDiscount: Currency;
    IssWithheld: Boolean;
    IssRate: Double;
  end;

  TRpsService = record
    ItemListService: string;
    Cnae: string;
    MunicipalTaxCode: string;
    Description: string;
    CityCode: string;
    IncidenceCityCode: string;
    IssExigibility: string;
    Values: TRpsValues;
  end;

  TRpsRequest = record
    Number: string;
    Series: string;
    RpsType: string;
    EmissionDate: string;
    Competence: string;
    NatureOfOperation: string;
    SpecialTaxRegime: string;
    SimplesNacional: Boolean;
    CulturalIncentive: Boolean;
    Production: Boolean;
    Lote: string;
    AdditionalInfo: string;
    Provider: TDFeParty;
    Taker: TDFeParty;
    Service: TRpsService;
  end;

{ strings / enums }
function DFeKindToStr(const AKind: TDFeKind): string;
function DocStatusToStr(const AStatus: TDocStatus): string;
function StrToDocStatus(const S: string; const ADefault: TDocStatus): TDocStatus;
function BackendToStr(const ABackend: TBackendKind): string;

{ errors }
function BadRequest(const AMessage: string; const ADetails: string = ''): EDFeError;
function Unauthorized(const AMessage: string): EDFeError;
function Forbidden(const AMessage: string): EDFeError;
function NotFound(const AWhat: string): EDFeError;
function Conflict(const ACode, AMessage: string; const ADetails: string = ''): EDFeError;
function Unprocessable(const ACode, AMessage: string; const ADetails: string = ''): EDFeError;
function UpstreamError(const AMessage: string; const ADetails: string = ''): EDFeError;

function ErrorBody(const ACode, AMessage, ARequestId, ADetails: string): string;

{ json helpers }
function ParseJsonObject(const AJson: string): TJSONObject;
function JsonGetStr(AObj: TJSONObject; const AName: string; const ADefault: string = ''): string;
function JsonGetStrReq(AObj: TJSONObject; const AName: string): string;
function JsonGetInt(AObj: TJSONObject; const AName: string; const ADefault: Int64 = 0): Int64;
function JsonGetFloat(AObj: TJSONObject; const AName: string; const ADefault: Double = 0): Double;
function JsonGetBool(AObj: TJSONObject; const AName: string; const ADefault: Boolean = False): Boolean;
function JsonGetObj(AObj: TJSONObject; const AName: string): TJSONObject;
function JsonGetArr(AObj: TJSONObject; const AName: string): TJSONArray;
function JsonStr(const S: string): TJSONString;
function DetailField(const AField, AMessage: string): string;

{ time / ids }
function NowIso: string;
function FormatDateIso(const ADate: TDateTime): string;
function ParseDateIso(const S: string; out ADate: TDateTime): Boolean;
function NewUuid: string;
function HashPayload(const S: string): string;

{ validation }
function OnlyDigits(const S: string): string;
function IsValidCnpj(const S: string): Boolean;
function IsValidCpf(const S: string): Boolean;
function IsValidCnpjCpf(const S: string): Boolean;
function NFeKeyCheckDigit(const AKey43: string): Integer;
function IsValidNFeKey(const AKey: string): Boolean;
function BuildNFeKey(const AUF, AYYYYMM, ACnpj, AModel, ASerie, ANumber: string;
  out AKey: string): Boolean;
function StateCode(const AUF: string): Integer;

{ xml helpers }
function XmlEscape(const S: string): string;
function StripXmlDeclaration(const S: string): string;
function ExtractNFeKey(const AXml: string): string;
function ExtractNFeEmitCnpj(const AXml: string): string;
function ExtractTagValue(const AXml, ATag: string; AStart: Integer = 1): string;
function BuildNfeProc(const ANFeXml, AProtXml: string): string;

{ money }
function RoundMoney(const AValue: Double): Double;
function FormatDecimal(const AValue: Double; const ADecimals: Integer = 2): string;
procedure ResetIssueResult(out AResult: TIssueResult);
procedure ResetServiceStatus(out AStatus: TServiceStatus);
procedure ResetDocument(out ADoc: TDocument);

implementation

{ ------------------------------------------------------------------ enums }

function DFeKindToStr(const AKind: TDFeKind): string;
begin
  case AKind of
    dkNFe:  Result := 'nfe';
    dkNFSe: Result := 'nfse';
  else
    Result := 'unknown';
  end;
end;

function DocStatusToStr(const AStatus: TDocStatus): string;
begin
  case AStatus of
    dsProcessing: Result := 'processing';
    dsAuthorized: Result := 'authorized';
    dsRejected:   Result := 'rejected';
    dsCancelled:  Result := 'cancelled';
    dsError:      Result := 'error';
  else
    Result := 'error';
  end;
end;

function StrToDocStatus(const S: string; const ADefault: TDocStatus): TDocStatus;
begin
  if SameText(S, 'processing') then Result := dsProcessing
  else if SameText(S, 'authorized') then Result := dsAuthorized
  else if SameText(S, 'rejected') then Result := dsRejected
  else if SameText(S, 'cancelled') then Result := dsCancelled
  else if SameText(S, 'error') then Result := dsError
  else Result := ADefault;
end;

function BackendToStr(const ABackend: TBackendKind): string;
begin
  if ABackend = bkACBr then Result := 'acbr' else Result := 'mock';
end;

{ ----------------------------------------------------------------- errors }

constructor EDFeError.Create(const AStatus: Integer; const ACode, AMessage: string;
  const ADetails: string);
begin
  inherited Create(AMessage);
  FStatus := AStatus;
  FCode := ACode;
  FDetails := ADetails;
end;

function BadRequest(const AMessage: string; const ADetails: string): EDFeError;
begin
  Result := EDFeError.Create(400, 'bad_request', AMessage, ADetails);
end;

function Unauthorized(const AMessage: string): EDFeError;
begin
  Result := EDFeError.Create(401, 'unauthorized', AMessage);
end;

function Forbidden(const AMessage: string): EDFeError;
begin
  Result := EDFeError.Create(403, 'forbidden', AMessage);
end;

function NotFound(const AWhat: string): EDFeError;
begin
  Result := EDFeError.Create(404, 'not_found', AWhat + ' not found');
end;

function Conflict(const ACode, AMessage: string; const ADetails: string): EDFeError;
begin
  Result := EDFeError.Create(409, ACode, AMessage, ADetails);
end;

function Unprocessable(const ACode, AMessage: string; const ADetails: string): EDFeError;
begin
  Result := EDFeError.Create(422, ACode, AMessage, ADetails);
end;

function UpstreamError(const AMessage: string; const ADetails: string): EDFeError;
begin
  Result := EDFeError.Create(502, 'upstream_error', AMessage, ADetails);
end;

function ErrorBody(const ACode, AMessage, ARequestId, ADetails: string): string;
var
  Root, Err: TJSONObject;
  D: TJSONData;
begin
  Root := TJSONObject.Create;
  try
    Err := TJSONObject.Create;
    Err.Add('code', ACode);
    Err.Add('message', AMessage);
    if ARequestId <> '' then
      Err.Add('request_id', ARequestId);
    if ADetails <> '' then
    begin
      try
        D := GetJSON(ADetails);
        Err.Add('details', D);
      except
        Err.Add('details', ADetails);
      end;
    end;
    Root.Add('error', Err);
    Result := Root.AsJSON;
  finally
    Root.Free;
  end;
end;

{ ------------------------------------------------------------- json utils }

function ParseJsonObject(const AJson: string): TJSONObject;
var
  D: TJSONData;
begin
  try
    D := GetJSON(AJson);
  except
    on E: Exception do
      raise BadRequest('Request body is not valid JSON: ' + E.Message);
  end;
  if not (D is TJSONObject) then
  begin
    D.Free;
    raise BadRequest('Request body must be a JSON object');
  end;
  Result := TJSONObject(D);
end;

function JsonGetStr(AObj: TJSONObject; const AName: string; const ADefault: string): string;
var
  D: TJSONData;
begin
  Result := ADefault;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  try
    Result := D.AsString;
  except
    Result := ADefault;
  end;
end;

function JsonGetStrReq(AObj: TJSONObject; const AName: string): string;
begin
  Result := Trim(JsonGetStr(AObj, AName, ''));
  if Result = '' then
    raise BadRequest('Missing required field "' + AName + '"',
      DetailField(AName, 'required'));
end;

function JsonGetInt(AObj: TJSONObject; const AName: string; const ADefault: Int64): Int64;
var
  D: TJSONData;
  FS: TFormatSettings;
begin
  Result := ADefault;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  try
    if D.JSONType = jtNumber then
      Result := D.AsInt64
    else
    begin
      FS := DefaultFormatSettings;
      FS.DecimalSeparator := '.';
      FS.ThousandSeparator := #0;
      Result := Trunc(StrToFloatDef(D.AsString, ADefault, FS));
    end;
  except
    Result := ADefault;
  end;
end;

function JsonGetFloat(AObj: TJSONObject; const AName: string; const ADefault: Double): Double;
var
  D: TJSONData;
  FS: TFormatSettings;
begin
  Result := ADefault;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  try
    if D.JSONType = jtNumber then
      Result := D.AsFloat
    else
    begin
      FS := DefaultFormatSettings;
      FS.DecimalSeparator := '.';
      FS.ThousandSeparator := #0;
      Result := StrToFloatDef(StringReplace(D.AsString, ',', '.', [rfReplaceAll]), ADefault, FS);
    end;
  except
    Result := ADefault;
  end;
end;

function JsonGetBool(AObj: TJSONObject; const AName: string; const ADefault: Boolean): Boolean;
var
  D: TJSONData;
begin
  Result := ADefault;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if (D = nil) or (D.JSONType = jtNull) then Exit;
  case D.JSONType of
    jtBoolean: Result := D.AsBoolean;
    jtNumber:  Result := D.AsInt64 <> 0;
  else
    Result := SameText(D.AsString, 'true') or (D.AsString = '1') or
      SameText(D.AsString, 'sim');
  end;
end;

function JsonGetObj(AObj: TJSONObject; const AName: string): TJSONObject;
var
  D: TJSONData;
begin
  Result := nil;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if D is TJSONObject then
    Result := TJSONObject(D);
end;

function JsonGetArr(AObj: TJSONObject; const AName: string): TJSONArray;
var
  D: TJSONData;
begin
  Result := nil;
  if AObj = nil then Exit;
  D := AObj.Find(AName);
  if D is TJSONArray then
    Result := TJSONArray(D);
end;

function JsonStr(const S: string): TJSONString;
begin
  Result := TJSONString.Create(S);
end;

function DetailField(const AField, AMessage: string): string;
var
  O: TJSONObject;
begin
  O := TJSONObject.Create;
  try
    O.Add('field', AField);
    O.Add('message', AMessage);
    Result := O.AsJSON;
  finally
    O.Free;
  end;
end;

{ -------------------------------------------------------------- time / ids }

function NowIso: string;
begin
  Result := FormatDateTime('yyyy-mm-dd"T"hh:nn:ss.zzz"Z"', LocalTimeToUniversal(Now));
end;

function FormatDateIso(const ADate: TDateTime): string;
begin
  Result := FormatDateTime('yyyy-mm-dd', ADate);
end;

function ParseDateIso(const S: string; out ADate: TDateTime): Boolean;
var
  Y, M, D: Integer;
begin
  Result := False;
  ADate := 0;
  if Length(S) < 10 then Exit;
  Y := StrToIntDef(Copy(S, 1, 4), 0);
  M := StrToIntDef(Copy(S, 6, 2), 0);
  D := StrToIntDef(Copy(S, 9, 2), 0);
  if (Y < 1900) or (Y > 2200) or (M < 1) or (M > 12) or (D < 1) or (D > 31) then Exit;
  try
    ADate := EncodeDate(Y, M, D);
    Result := True;
  except
    Result := False;
  end;
end;

function NewUuid: string;
var
  G: TGUID;
begin
  CreateGUID(G);
  Result := LowerCase(Copy(GUIDToString(G), 2, 36));
end;

function HashPayload(const S: string): string;
begin
  Result := LowerCase(MD5Print(MD5String(S)));
end;

{ -------------------------------------------------------------- validation }

function OnlyDigits(const S: string): string;
var
  I: Integer;
begin
  Result := '';
  for I := 1 to Length(S) do
    if (S[I] >= '0') and (S[I] <= '9') then
      Result := Result + S[I];
end;

function IsValidCnpj(const S: string): Boolean;
var
  D: string;
  I, Sum, W, D1, D2: Integer;
  C: Char;
begin
  D := OnlyDigits(S);
  Result := False;
  if Length(D) <> 14 then Exit;
  if D = StringOfChar(D[1], 14) then Exit;

  Sum := 0;
  W := 5;
  for I := 1 to 12 do
  begin
    C := D[I];
    Sum := Sum + (Ord(C) - Ord('0')) * W;
    Dec(W);
    if W < 2 then W := 9;
  end;
  D1 := 11 - (Sum mod 11);
  if D1 >= 10 then D1 := 0;

  Sum := 0;
  W := 6;
  for I := 1 to 13 do
  begin
    C := D[I];
    Sum := Sum + (Ord(C) - Ord('0')) * W;
    Dec(W);
    if W < 2 then W := 9;
  end;
  D2 := 11 - (Sum mod 11);
  if D2 >= 10 then D2 := 0;

  Result := (Ord(D[13]) - Ord('0') = D1) and (Ord(D[14]) - Ord('0') = D2);
end;

function IsValidCpf(const S: string): Boolean;
var
  D: string;
  I, Sum, D1, D2: Integer;
begin
  D := OnlyDigits(S);
  Result := False;
  if Length(D) <> 11 then Exit;
  if D = StringOfChar(D[1], 11) then Exit;

  Sum := 0;
  for I := 1 to 9 do
    Sum := Sum + (Ord(D[I]) - Ord('0')) * (11 - I);
  D1 := 11 - (Sum mod 11);
  if D1 >= 10 then D1 := 0;

  Sum := 0;
  for I := 1 to 10 do
    Sum := Sum + (Ord(D[I]) - Ord('0')) * (12 - I);
  D2 := 11 - (Sum mod 11);
  if D2 >= 10 then D2 := 0;

  Result := (Ord(D[10]) - Ord('0') = D1) and (Ord(D[11]) - Ord('0') = D2);
end;

function IsValidCnpjCpf(const S: string): Boolean;
var
  D: string;
begin
  D := OnlyDigits(S);
  if Length(D) = 14 then
    Result := IsValidCnpj(D)
  else if Length(D) = 11 then
    Result := IsValidCpf(D)
  else
    Result := False;
end;

function NFeKeyCheckDigit(const AKey43: string): Integer;
var
  I, Sum, W, V: Integer;
begin
  Sum := 0;
  W := 2;
  for I := Length(AKey43) downto 1 do
  begin
    V := Ord(AKey43[I]) - Ord('0');
    Sum := Sum + V * W;
    Inc(W);
    if W > 9 then W := 2;
  end;
  Result := 11 - (Sum mod 11);
  if Result >= 10 then
    Result := 0;
end;

function IsValidNFeKey(const AKey: string): Boolean;
var
  K: string;
  UF, MM: Integer;
begin
  K := OnlyDigits(AKey);
  Result := False;
  if Length(K) <> 44 then Exit;
  UF := StrToIntDef(Copy(K, 1, 2), 0);
  MM := StrToIntDef(Copy(K, 5, 2), 0);
  if (UF < 11) or (UF > 53) then Exit;
  if (MM < 1) or (MM > 12) then Exit;
  if (Copy(K, 21, 2) <> '55') and (Copy(K, 21, 2) <> '65') then Exit;
  Result := NFeKeyCheckDigit(Copy(K, 1, 43)) = (Ord(K[44]) - Ord('0'));
end;

function BuildNFeKey(const AUF, AYYYYMM, ACnpj, AModel, ASerie, ANumber: string;
  out AKey: string): Boolean;
var
  Base: string;
  UF, Serie, Num: Integer;
begin
  Result := False;
  AKey := '';
  UF := StrToIntDef(OnlyDigits(AUF), 0);
  Serie := StrToIntDef(OnlyDigits(ASerie), 0);
  Num := StrToIntDef(OnlyDigits(ANumber), 0);
  if (UF < 11) or (UF > 53) then Exit;
  if Length(OnlyDigits(AYYYYMM)) <> 4 then Exit;
  if Length(OnlyDigits(ACnpj)) <> 14 then Exit;
  if (AModel <> '55') and (AModel <> '65') then Exit;
  if (Serie < 0) or (Serie > 999) then Exit;
  if (Num < 1) or (Num > 999999999) then Exit;

  Base := Format('%.2d', [UF]) + Copy(OnlyDigits(AYYYYMM), 1, 2) +
    Copy(OnlyDigits(AYYYYMM), 3, 2) + OnlyDigits(ACnpj) +
    AModel + Format('%.3d', [Serie]) + Format('%.9d', [Num]) + '1' + '00000001';
  if Length(Base) <> 43 then Exit;
  AKey := Base + IntToStr(NFeKeyCheckDigit(Base));
  Result := IsValidNFeKey(AKey);
end;

function StateCode(const AUF: string): Integer;
const
  UFS: array[0..26] of string = (
    'RO','AC','AM','RR','PA','AP','TO','MA','PI','CE','RN','PB','PE','AL',
    'SE','BA','MG','ES','RJ','SP','PR','SC','RS','MS','MT','GO','DF');
  CODES: array[0..26] of Integer = (
    11,12,13,14,15,16,17,21,22,23,24,25,26,27,28,29,31,32,33,35,41,42,43,
    50,51,52,53);
var
  I: Integer;
begin
  Result := 0;
  for I := 0 to 26 do
    if SameText(AUF, UFS[I]) then
    begin
      Result := CODES[I];
      Exit;
    end;
end;

{ --------------------------------------------------------------------- xml }

function XmlEscape(const S: string): string;
begin
  Result := StringReplace(S, '&', '&amp;', [rfReplaceAll]);
  Result := StringReplace(Result, '<', '&lt;', [rfReplaceAll]);
  Result := StringReplace(Result, '>', '&gt;', [rfReplaceAll]);
  Result := StringReplace(Result, '"', '&quot;', [rfReplaceAll]);
  Result := StringReplace(Result, '''', '&apos;', [rfReplaceAll]);
end;

function StripXmlDeclaration(const S: string): string;
var
  P, Q: Integer;
begin
  Result := Trim(S);
  if Copy(Result, 1, 5) = '<?xml' then
  begin
    P := Pos('?>', Result);
    if P > 0 then
      Result := Trim(Copy(Result, P + 2, Length(Result)));
  end;
  { remove a UTF-8 BOM if present }
  if Copy(Result, 1, 3) = #$EF#$BB#$BF then
    Result := Copy(Result, 4, Length(Result));
  Q := Pos('<', Result);
  if Q > 1 then
    Result := Copy(Result, Q, Length(Result));
end;

function ExtractTagValue(const AXml, ATag: string; AStart: Integer): string;
var
  P, Q: Integer;
  OpenTag, CloseTag: string;
begin
  Result := '';
  OpenTag := '<' + ATag;
  CloseTag := '</' + ATag + '>';
  P := PosEx(OpenTag, AXml, AStart);
  if P = 0 then Exit;
  P := PosEx('>', AXml, P);
  if P = 0 then Exit;
  Q := PosEx(CloseTag, AXml, P + 1);
  if Q = 0 then Exit;
  Result := Trim(Copy(AXml, P + 1, Q - P - 1));
end;

function ExtractNFeKey(const AXml: string): string;
var
  P, I: Integer;
  C: Char;
  Candidate: string;
begin
  Result := '';
  P := Pos('Id="NFe', AXml);
  if P = 0 then
    P := Pos('Id=''NFe', AXml);
  if P = 0 then
    P := Pos('<chNFe>', AXml);
  if P = 0 then Exit;

  if Copy(AXml, P, 7) = '<chNFe>' then
    P := P + 7
  else
    P := P + 7; { Id="NFe or Id='NFe }

  Candidate := '';
  I := P;
  while (I <= Length(AXml)) and (Length(Candidate) < 44) do
  begin
    C := AXml[I];
    if (C >= '0') and (C <= '9') then
      Candidate := Candidate + C
    else
      Break;
    Inc(I);
  end;
  if Length(Candidate) <> 44 then Exit;
  { the key must be followed by a non-digit / tag delimiter }
  if IsValidNFeKey(Candidate) or (Length(OnlyDigits(Candidate)) = 44) then
    Result := Candidate;
end;

function ExtractNFeEmitCnpj(const AXml: string): string;
var
  P: Integer;
  EmitXml: string;
begin
  Result := '';
  P := Pos('<emit>', AXml);
  if P = 0 then Exit;
  EmitXml := Copy(AXml, P, Length(AXml));
  Result := OnlyDigits(ExtractTagValue(EmitXml, 'CNPJ'));
  if Length(Result) <> 14 then
    Result := '';
end;

function BuildNfeProc(const ANFeXml, AProtXml: string): string;
var
  NFe, Prot: string;
begin
  NFe := StripXmlDeclaration(ANFeXml);
  Prot := StripXmlDeclaration(AProtXml);
  if NFe = '' then
  begin
    Result := Prot;
    Exit;
  end;
  if Prot = '' then
  begin
    Result := NFe;
    Exit;
  end;
  Result := '<?xml version="1.0" encoding="UTF-8"?>' +
    '<nfeProc xmlns="' + NFE_NAMESPACE + '" versao="4.00">' +
    NFe + Prot + '</nfeProc>';
end;

function RoundMoney(const AValue: Double): Double;
begin
  Result := Round(AValue * 100) / 100;
end;

function FormatDecimal(const AValue: Double; const ADecimals: Integer): string;
var
  FS: TFormatSettings;
  Fmt: string;
begin
  FS := DefaultFormatSettings;
  FS.DecimalSeparator := '.';
  FS.ThousandSeparator := #0;
  Fmt := '0';
  if ADecimals > 0 then
    Fmt := Fmt + '.' + StringOfChar('0', ADecimals);
  Result := FormatFloat(Fmt, AValue, FS);
end;

procedure ResetIssueResult(out AResult: TIssueResult);
begin
  AResult.Success := False;
  AResult.Replayed := False;
  AResult.Status := dsError;
  AResult.Chave := '';
  AResult.Numero := '';
  AResult.Serie := '';
  AResult.Cnpj := '';
  AResult.Protocolo := '';
  AResult.Recibo := '';
  AResult.CodigoVerificacao := '';
  AResult.Link := '';
  AResult.CStat := 0;
  AResult.XMotivo := '';
  AResult.Ambiente := '';
  AResult.XmlSent := '';
  AResult.XmlResult := '';
end;

procedure ResetServiceStatus(out AStatus: TServiceStatus);
begin
  AStatus.Online := False;
  AStatus.UF := '';
  AStatus.Ambiente := '';
  AStatus.Versao := '';
  AStatus.CStat := 0;
  AStatus.XMotivo := '';
  AStatus.Tempo := 0;
end;

procedure ResetDocument(out ADoc: TDocument);
begin
  ADoc.Id := 0;
  ADoc.Kind := dkNFe;
  ADoc.Chave := '';
  ADoc.Numero := '';
  ADoc.Serie := '';
  ADoc.Cnpj := '';
  ADoc.Status := dsError;
  ADoc.CStat := 0;
  ADoc.XMotivo := '';
  ADoc.Protocolo := '';
  ADoc.CodigoVerificacao := '';
  ADoc.Link := '';
  ADoc.Ambiente := '';
  ADoc.Backend := '';
  ADoc.RequestId := '';
  ADoc.IdempotencyKey := '';
  ADoc.PayloadHash := '';
  ADoc.CreatedAt := '';
  ADoc.UpdatedAt := '';
end;

end.
