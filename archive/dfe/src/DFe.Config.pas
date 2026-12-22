{ Configuração por variáveis de ambiente (e um .env opcional). }
unit DFe.Config;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils;

type
  TDFeConfig = class
  public
    DataDir: string;
    DbPath: string;
    SecretKey: string;
    LogLevel: string;

    HttpPort: Integer;
    HttpBind: string;
    HttpsPort: Integer;
    HttpsBind: string;
    TlsCert: string;
    TlsKey: string;
    AopEnabled: Boolean;
    AopCA: string;
    TrustProxyHeaders: Boolean;
    HttpThreads: Integer;
    HttpTimeoutMs: Integer;
    MaxBodyBytes: Int64;
    PublicBaseURL: string;

    AllowedIPs: TStringList;
    TrustedProxies: TStringList;
    AllowedClientIds: TStringList;
    TokenTTL: Integer;
    BootstrapClientId: string;
    BootstrapClientSecret: string;
    BootstrapClientScopes: string;

    Workers: Integer;
    SyncWaitMs: Integer;
    SchemasDir: string;
    BoletoLogosDir: string;        // logotipos dos bancos (NNN.png) para o PDF do boleto
    Docs: Boolean;                 // /docs (Scalar) e /openapi/v1.json
    NFSeIniDir: string;
    WsTimeoutMs: Integer;
    WsRetries: Integer;
    NFSeNacionalVersao: string;

    RespTecCNPJ, RespTecContato, RespTecEmail, RespTecFone, RespTecCSRT: string;
    RespTecIdCSRT: Integer;

    SmtpHost, SmtpUser, SmtpPass, SmtpFrom, SmtpFromName: string;
    SmtpPort: Integer;
    SmtpSSL, SmtpTLS: Boolean;

    constructor Create;
    destructor Destroy; override;
    procedure Load;
  end;

var
  Config: TDFeConfig;

function Env(const Name: string; const Def: string = ''): string;
function EnvInt(const Name: string; Def: Integer): Integer;
function EnvBool(const Name: string; Def: Boolean): Boolean;

implementation

var
  DotEnv: TStringList = nil;

procedure LoadDotEnv;
var
  FileName, Line, Key, Value: string;
  L: TStringList;
  I, P: Integer;
begin
  DotEnv := TStringList.Create;
  FileName := GetEnvironmentVariable('DFE_ENV_FILE');
  if FileName = '' then
    FileName := '.env';
  if not FileExists(FileName) then Exit;
  L := TStringList.Create;
  try
    L.LoadFromFile(FileName);
    for I := 0 to L.Count - 1 do
    begin
      Line := Trim(L[I]);
      if (Line = '') or (Line[1] = '#') then Continue;
      P := Pos('=', Line);
      if P = 0 then Continue;
      Key := Trim(Copy(Line, 1, P - 1));
      Value := Trim(Copy(Line, P + 1, MaxInt));
      if (Length(Value) >= 2) and (Value[1] in ['"', '''']) and (Value[Length(Value)] = Value[1]) then
        Value := Copy(Value, 2, Length(Value) - 2);
      DotEnv.Values[Key] := Value;
    end;
  finally
    L.Free;
  end;
end;

function Env(const Name: string; const Def: string): string;
begin
  Result := GetEnvironmentVariable(Name);
  if (Result = '') and Assigned(DotEnv) then
    Result := DotEnv.Values[Name];
  if Result = '' then
    Result := Def;
end;

function EnvInt(const Name: string; Def: Integer): Integer;
begin
  Result := StrToIntDef(Env(Name, ''), Def);
end;

function EnvBool(const Name: string; Def: Boolean): Boolean;
var
  S: string;
begin
  S := LowerCase(Env(Name, ''));
  if S = '' then
    Result := Def
  else
    Result := (S = '1') or (S = 'true') or (S = 'yes') or (S = 'sim') or (S = 'on');
end;

procedure SplitList(const S: string; L: TStrings);
var
  Parts: TStringArray;
  P: string;
begin
  L.Clear;
  Parts := S.Split([',', ' ', ';']);
  for P in Parts do
    if Trim(P) <> '' then
      L.Add(Trim(P));
end;

{ TDFeConfig }

constructor TDFeConfig.Create;
begin
  AllowedIPs := TStringList.Create;
  AllowedClientIds := TStringList.Create;
  TrustedProxies := TStringList.Create;
end;

destructor TDFeConfig.Destroy;
begin
  AllowedIPs.Free;
  AllowedClientIds.Free;
  TrustedProxies.Free;
  inherited Destroy;
end;

procedure TDFeConfig.Load;
begin
  if DotEnv = nil then
    LoadDotEnv;
  DataDir := ExcludeTrailingPathDelimiter(Env('DFE_DATA_DIR', './data'));
  DbPath := Env('DFE_DB_PATH', DataDir + '/dfe.db');
  SecretKey := Env('DFE_SECRET_KEY', '');
  LogLevel := LowerCase(Env('DFE_LOG_LEVEL', 'info'));

  HttpPort := EnvInt('DFE_HTTP_PORT', 8080);
  HttpBind := Env('DFE_HTTP_BIND', '0.0.0.0');
  HttpsPort := EnvInt('DFE_HTTPS_PORT', 0);
  HttpsBind := Env('DFE_HTTPS_BIND', '0.0.0.0');
  TlsCert := Env('DFE_TLS_CERT', '');
  TlsKey := Env('DFE_TLS_KEY', '');
  AopEnabled := EnvBool('DFE_AOP', False);
  AopCA := Env('DFE_AOP_CA', '');
  TrustProxyHeaders := EnvBool('DFE_TRUST_PROXY_HEADERS', AopEnabled);
  HttpThreads := EnvInt('DFE_HTTP_THREADS', 32);
  HttpTimeoutMs := EnvInt('DFE_HTTP_TIMEOUT_MS', 60000);
  MaxBodyBytes := EnvInt('DFE_MAX_BODY_BYTES', 16 * 1024 * 1024);
  PublicBaseURL := Env('DFE_PUBLIC_URL', '');

  SplitList(Env('DFE_ALLOWED_IPS', ''), AllowedIPs);
  SplitList(Env('DFE_ALLOWED_CLIENT_IDS', ''), AllowedClientIds);
  SplitList(Env('DFE_TRUSTED_PROXIES', ''), TrustedProxies);
  TokenTTL := EnvInt('DFE_TOKEN_TTL', 30 * 24 * 3600);
  BootstrapClientId := Env('DFE_CLIENT_ID', '');
  BootstrapClientSecret := Env('DFE_CLIENT_SECRET', '');
  BootstrapClientScopes := Env('DFE_CLIENT_SCOPES', 'empresa nfe nfse boleto conta');

  Workers := EnvInt('DFE_WORKERS', 4);
  if Workers < 1 then Workers := 1;
  SyncWaitMs := EnvInt('DFE_SYNC_WAIT_MS', 20000);
  SchemasDir := Env('DFE_SCHEMAS_DIR', './schemas');
  Docs := EnvBool('DFE_DOCS', True);
  BoletoLogosDir := Env('DFE_BOLETO_LOGOS_DIR', '/opt/acbr/Fontes/ACBrBoleto/Logos/Colorido/png');
  NFSeIniDir := Env('DFE_NFSE_INI_DIR', '');
  WsTimeoutMs := EnvInt('DFE_WS_TIMEOUT_MS', 30000);
  WsRetries := EnvInt('DFE_WS_RETRIES', 3);
  NFSeNacionalVersao := Env('DFE_NFSE_NACIONAL_VERSAO', '1.01');

  RespTecCNPJ := Env('DFE_RESPTEC_CNPJ', '');
  RespTecContato := Env('DFE_RESPTEC_CONTATO', '');
  RespTecEmail := Env('DFE_RESPTEC_EMAIL', '');
  RespTecFone := Env('DFE_RESPTEC_FONE', '');
  RespTecIdCSRT := EnvInt('DFE_RESPTEC_IDCSRT', 0);
  RespTecCSRT := Env('DFE_RESPTEC_CSRT', '');

  SmtpHost := Env('DFE_SMTP_HOST', '');
  SmtpPort := EnvInt('DFE_SMTP_PORT', 587);
  SmtpUser := Env('DFE_SMTP_USER', '');
  SmtpPass := Env('DFE_SMTP_PASSWORD', '');
  SmtpFrom := Env('DFE_SMTP_FROM', '');
  SmtpFromName := Env('DFE_SMTP_FROM_NAME', 'Documentos fiscais');
  SmtpSSL := EnvBool('DFE_SMTP_SSL', SmtpPort = 465);
  SmtpTLS := EnvBool('DFE_SMTP_TLS', SmtpPort = 587);
end;

initialization
  Config := TDFeConfig.Create;

finalization
  Config.Free;
  DotEnv.Free;
end.
