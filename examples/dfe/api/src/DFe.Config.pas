unit DFe.Config;
{ Configuration loaded from environment variables, with optional .env support. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, DFe.Types;

type
  TDFeConfig = class
  private
    FEnv: TStringList;
    FApiKeys: TStringList;
    FHost: string;
    FPort: Integer;
    FBackend: TBackendKind;
    FDataDir: string;
    FDbPath: string;
    FLogLevel: string;
    FMaxBodyBytes: Int64;
    FCorsOrigins: string;
    FNFeUF: string;
    FNFeAmbiente: string;
    FNFeModel: string;
    FNFeVersion: string;
    FNFeSincrono: Boolean;
    FNFeLote: string;
    FNFSeUF: string;
    FNFSeCityCode: string;
    FNFSeAmbiente: string;
    FNFSeSincrono: Boolean;
    FNFSeLote: string;
    FNFSeIniCidades: string;
    FNFSeIniProvedor: string;
    FCertPfx: string;
    FCertPassword: string;
    FCertSerial: string;
    FSchemasPath: string;
    FEmitterCnpj: string;
    FEmitterIm: string;
    FEmitterName: string;
    FEmitterEmail: string;
    FRespTecCnpj: string;
    FRespTecContact: string;
    FRespTecEmail: string;
    FRespTecPhone: string;
    FRespTecIdCsrt: string;
    FRespTecCsrt: string;
    FTimeoutMs: Integer;
    FRetries: Integer;
    FOpenSslDir: string;
    procedure LoadDotEnv(const AFileName: string);
    procedure LoadFromEnvironment;
    procedure Validate;
    function GetVar(const AName, ADefault: string): string;
    function GetVarInt(const AName: string; ADefault: Integer): Integer;
    function GetVarBool(const AName: string; ADefault: Boolean): Boolean;
  public
    constructor Create;
    destructor Destroy; override;

    function IsValidApiKey(const AKey: string): Boolean;
    procedure EnsureDirectories;
    function NFeAmbienteProducao: Boolean;
    function NFSeAmbienteProducao: Boolean;

    property ApiKeys: TStringList read FApiKeys;
    property Host: string read FHost;
    property Port: Integer read FPort;
    property Backend: TBackendKind read FBackend;
    property DataDir: string read FDataDir;
    property DbPath: string read FDbPath;
    property LogLevel: string read FLogLevel;
    property MaxBodyBytes: Int64 read FMaxBodyBytes;
    property CorsOrigins: string read FCorsOrigins;
    property NFeUF: string read FNFeUF;
    property NFeAmbiente: string read FNFeAmbiente;
    property NFeModel: string read FNFeModel;
    property NFeVersion: string read FNFeVersion;
    property NFeSincrono: Boolean read FNFeSincrono;
    property NFeLote: string read FNFeLote;
    property NFSeUF: string read FNFSeUF;
    property NFSeCityCode: string read FNFSeCityCode;
    property NFSeAmbiente: string read FNFSeAmbiente;
    property NFSeSincrono: Boolean read FNFSeSincrono;
    property NFSeLote: string read FNFSeLote;
    property NFSeIniCidades: string read FNFSeIniCidades;
    property NFSeIniProvedor: string read FNFSeIniProvedor;
    property CertPfx: string read FCertPfx;
    property CertPassword: string read FCertPassword;
    property CertSerial: string read FCertSerial;
    property SchemasPath: string read FSchemasPath;
    property EmitterCnpj: string read FEmitterCnpj;
    property EmitterIm: string read FEmitterIm;
    property EmitterName: string read FEmitterName;
    property EmitterEmail: string read FEmitterEmail;
    property RespTecCnpj: string read FRespTecCnpj;
    property RespTecContact: string read FRespTecContact;
    property RespTecEmail: string read FRespTecEmail;
    property RespTecPhone: string read FRespTecPhone;
    property RespTecIdCsrt: string read FRespTecIdCsrt;
    property RespTecCsrt: string read FRespTecCsrt;
    property TimeoutMs: Integer read FTimeoutMs;
    property Retries: Integer read FRetries;
    property OpenSslDir: string read FOpenSslDir;
  end;

function EnvStr(const AName, ADefault: string): string;
function EnvInt(const AName: string; ADefault: Integer): Integer;
function EnvBool(const AName: string; ADefault: Boolean): Boolean;

implementation

function EnvStr(const AName, ADefault: string): string;
begin
  Result := GetEnvironmentVariable(AName);
  if Result = '' then
    Result := ADefault;
end;

function EnvInt(const AName: string; ADefault: Integer): Integer;
begin
  Result := StrToIntDef(Trim(GetEnvironmentVariable(AName)), ADefault);
end;

function EnvBool(const AName: string; ADefault: Boolean): Boolean;
var
  V: string;
begin
  V := LowerCase(Trim(GetEnvironmentVariable(AName)));
  if V = '' then
    Result := ADefault
  else if (V = '1') or (V = 'true') or (V = 'yes') or (V = 'sim') or (V = 'on') then
    Result := True
  else if (V = '0') or (V = 'false') or (V = 'no') or (V = 'nao') or (V = 'off') then
    Result := False
  else
    Result := ADefault;
end;

constructor TDFeConfig.Create;
var
  EnvFile: string;
begin
  inherited Create;
  FEnv := TStringList.Create;
  FEnv.NameValueSeparator := '=';
  FApiKeys := TStringList.Create;
  FApiKeys.Delimiter := ',';
  FApiKeys.StrictDelimiter := True;

  EnvFile := EnvStr('DFE_ENV_FILE', '.env');
  LoadDotEnv(EnvFile);
  LoadFromEnvironment;
  Validate;
end;

destructor TDFeConfig.Destroy;
begin
  FEnv.Free;
  FApiKeys.Free;
  inherited Destroy;
end;

procedure TDFeConfig.LoadDotEnv(const AFileName: string);
var
  Lines: TStringList;
  I, P: Integer;
  Line, Key, Value: string;
begin
  if not FileExists(AFileName) then Exit;
  Lines := TStringList.Create;
  try
    Lines.LoadFromFile(AFileName);
    for I := 0 to Lines.Count - 1 do
    begin
      Line := Trim(Lines[I]);
      if (Line = '') or (Line[1] = '#') then Continue;
      if Copy(Line, 1, 7) = 'export ' then
        Line := Trim(Copy(Line, 8, Length(Line)));
      P := Pos('=', Line);
      if P <= 1 then Continue;
      Key := Trim(Copy(Line, 1, P - 1));
      Value := Trim(Copy(Line, P + 1, Length(Line)));
      if (Length(Value) >= 2) and
         (((Value[1] = '"') and (Value[Length(Value)] = '"')) or
          ((Value[1] = '''') and (Value[Length(Value)] = ''''))) then
        Value := Copy(Value, 2, Length(Value) - 2);
      { real environment variables win over .env: checked when read }
      FEnv.Values[Key] := Value;
    end;
  finally
    Lines.Free;
  end;
end;

procedure TDFeConfig.LoadFromEnvironment;
begin
  FHost := GetVar('DFE_HOST', '0.0.0.0');
  FPort := GetVarInt('DFE_PORT', 8080);

  if SameText(GetVar('DFE_BACKEND', 'mock'), 'acbr') then
    FBackend := bkACBr
  else
    FBackend := bkMock;

  FDataDir := ExcludeTrailingPathDelimiter(GetVar('DFE_DATA_DIR', 'data'));
  FDbPath := GetVar('DFE_DB_PATH', IncludeTrailingPathDelimiter(FDataDir) + 'dfe.db');
  FLogLevel := LowerCase(GetVar('DFE_LOG_LEVEL', 'info'));
  FMaxBodyBytes := StrToInt64Def(GetVar('DFE_MAX_BODY_BYTES', '4194304'), 4194304);
  FCorsOrigins := GetVar('DFE_CORS_ORIGINS', '*');

  FApiKeys.Clear;
  FApiKeys.DelimitedText := GetVar('DFE_API_KEYS', '');
  while (FApiKeys.Count > 0) and (Trim(FApiKeys[FApiKeys.Count - 1]) = '') do
    FApiKeys.Delete(FApiKeys.Count - 1);

  FNFeUF := UpperCase(GetVar('DFE_NFE_UF', 'SP'));
  FNFeAmbiente := LowerCase(GetVar('DFE_NFE_AMBIENTE', 'homologacao'));
  FNFeModel := GetVar('DFE_NFE_MODEL', '55');
  FNFeVersion := GetVar('DFE_NFE_VERSION', '4.00');
  FNFeSincrono := GetVarBool('DFE_NFE_SINCRONO', True);
  FNFeLote := GetVar('DFE_NFE_LOTE', '1');

  FNFSeUF := UpperCase(GetVar('DFE_NFSE_UF', 'SP'));
  FNFSeCityCode := GetVar('DFE_NFSE_CITY_CODE', '3550308');
  FNFSeAmbiente := LowerCase(GetVar('DFE_NFSE_AMBIENTE', 'homologacao'));
  FNFSeSincrono := GetVarBool('DFE_NFSE_SINCRONO', True);
  FNFSeLote := GetVar('DFE_NFSE_LOTE', '1');
  FNFSeIniCidades := GetVar('DFE_NFSE_INI_CIDADES', FDataDir);
  FNFSeIniProvedor := GetVar('DFE_NFSE_INI_PROVEDOR', FDataDir);

  FCertPfx := GetVar('DFE_CERT_PFX', '');
  FCertPassword := GetVar('DFE_CERT_PASSWORD', '');
  FCertSerial := GetVar('DFE_CERT_SERIAL', '');
  FSchemasPath := GetVar('DFE_SCHEMAS_PATH', '');

  FEmitterCnpj := OnlyDigits(GetVar('DFE_EMITTER_CNPJ', ''));
  FEmitterIm := GetVar('DFE_EMITTER_IM', '');
  FEmitterName := GetVar('DFE_EMITTER_NAME', '');
  FEmitterEmail := GetVar('DFE_EMITTER_EMAIL', '');

  FRespTecCnpj := OnlyDigits(GetVar('DFE_RESPTEC_CNPJ', ''));
  FRespTecContact := GetVar('DFE_RESPTEC_CONTACT', '');
  FRespTecEmail := GetVar('DFE_RESPTEC_EMAIL', '');
  FRespTecPhone := GetVar('DFE_RESPTEC_PHONE', '');
  FRespTecIdCsrt := GetVar('DFE_RESPTEC_IDCSRT', '');
  FRespTecCsrt := GetVar('DFE_RESPTEC_CSRT', '');

  FTimeoutMs := GetVarInt('DFE_TIMEOUT_MS', 30000);
  FRetries := GetVarInt('DFE_RETRIES', 2);
  FOpenSslDir := GetVar('DFE_OPENSSL_DIR', '');
end;

function TDFeConfig.GetVar(const AName, ADefault: string): string;
begin
  Result := GetEnvironmentVariable(AName);
  if Result = '' then
    Result := FEnv.Values[AName];
  if Result = '' then
    Result := ADefault;
end;

function TDFeConfig.GetVarInt(const AName: string; ADefault: Integer): Integer;
begin
  Result := StrToIntDef(Trim(GetVar(AName, '')), ADefault);
end;

function TDFeConfig.GetVarBool(const AName: string; ADefault: Boolean): Boolean;
var
  V: string;
begin
  V := LowerCase(Trim(GetVar(AName, '')));
  if V = '' then
    Result := ADefault
  else if (V = '1') or (V = 'true') or (V = 'yes') or (V = 'sim') or (V = 'on') then
    Result := True
  else if (V = '0') or (V = 'false') or (V = 'no') or (V = 'nao') or (V = 'off') then
    Result := False
  else
    Result := ADefault;
end;

procedure TDFeConfig.Validate;
var
  I: Integer;
  HasKey: Boolean;
begin
  if FApiKeys.Count = 0 then
    raise Exception.Create(
      'DFE_API_KEYS is empty. Configure at least one API key (comma separated) ' +
      'before starting the service.');

  for I := 0 to FApiKeys.Count - 1 do
    FApiKeys[I] := Trim(FApiKeys[I]);

  { Reject configurations such as DFE_API_KEYS="," which produce entries but
    no usable key. }
  HasKey := False;
  for I := 0 to FApiKeys.Count - 1 do
    if FApiKeys[I] <> '' then
    begin
      HasKey := True;
      Break;
    end;
  if not HasKey then
    raise Exception.Create(
      'DFE_API_KEYS does not contain a usable key. Configure at least one ' +
      'non-empty API key.');

  if (FPort <= 0) or (FPort > 65535) then
    raise Exception.CreateFmt('Invalid DFE_PORT: %d', [FPort]);

  if (FNFeAmbiente <> 'homologacao') and (FNFeAmbiente <> 'producao') then
    raise Exception.Create('DFE_NFE_AMBIENTE must be "homologacao" or "producao"');

  if (FNFSeAmbiente <> 'homologacao') and (FNFSeAmbiente <> 'producao') then
    raise Exception.Create('DFE_NFSE_AMBIENTE must be "homologacao" or "producao"');

  if (FNFeModel <> '55') and (FNFeModel <> '65') then
    raise Exception.Create('DFE_NFE_MODEL must be "55" (NF-e) or "65" (NFC-e)');

  if StateCode(FNFeUF) = 0 then
    raise Exception.Create('DFE_NFE_UF is not a valid Brazilian state code: ' + FNFeUF);

  if FMaxBodyBytes < 1024 then
    raise Exception.Create('DFE_MAX_BODY_BYTES is too small');

  if FBackend = bkACBr then
  begin
    if FCertPfx = '' then
      raise Exception.Create('DFE_CERT_PFX is required when DFE_BACKEND=acbr');
    if FCertPassword = '' then
      raise Exception.Create('DFE_CERT_PASSWORD is required when DFE_BACKEND=acbr');
    if FEmitterCnpj = '' then
      raise Exception.Create('DFE_EMITTER_CNPJ is required when DFE_BACKEND=acbr');
    if FNFSeCityCode = '' then
      raise Exception.Create('DFE_NFSE_CITY_CODE is required when DFE_BACKEND=acbr');
  end;
end;

function TDFeConfig.IsValidApiKey(const AKey: string): Boolean;
var
  I, J: Integer;
  Candidate: string;
  Diff: Integer;
begin
  Result := False;
  if AKey = '' then Exit;
  for I := 0 to FApiKeys.Count - 1 do
  begin
    Candidate := FApiKeys[I];
    if Candidate = '' then Continue;
    { constant-time-ish comparison: always walks the candidate length }
    if Length(Candidate) = Length(AKey) then
    begin
      Diff := 0;
      for J := 1 to Length(Candidate) do
        Diff := Diff or (Ord(Candidate[J]) xor Ord(AKey[J]));
      if Diff = 0 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

procedure TDFeConfig.EnsureDirectories;
begin
  if not DirectoryExists(FDataDir) then
    ForceDirectories(FDataDir);
  if not DirectoryExists(IncludeTrailingPathDelimiter(FDataDir) + 'xml') then
    ForceDirectories(IncludeTrailingPathDelimiter(FDataDir) + 'xml');
  if FSchemasPath <> '' then
    FSchemasPath := ExcludeTrailingPathDelimiter(FSchemasPath);
end;

function TDFeConfig.NFeAmbienteProducao: Boolean;
begin
  Result := SameText(FNFeAmbiente, 'producao');
end;

function TDFeConfig.NFSeAmbienteProducao: Boolean;
begin
  Result := SameText(FNFSeAmbiente, 'producao');
end;

end.
