{ OAuth 2.0 client_credentials, como a ACBr API (Keycloak):
  POST /realms/ACBrAPI/protocol/openid-connect/token (também /oauth/token).
  Os segredos dos clientes e os tokens ficam só como SHA-256 no banco. }
unit DFe.Auth;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, DFe.Http;

const
  AllScopes = 'empresa nfe nfse boleto conta';

procedure HandleToken(Req: THttpRequest; Res: THttpResponse);
{ Confere o Bearer; preenche Req.ClientId e Req.Scopes. Falso = já respondeu }
function Authenticate(Req: THttpRequest; Res: THttpResponse): Boolean;
function HasScope(const Scopes, Scope: string): Boolean;

function CreateClient(const ClientId, Name, Scopes: string; const Secret: string = ''): string;
procedure SetClientSecret(const ClientId, Secret: string);
procedure DeleteClient(const ClientId: string);
function ListClients: TJSONArray;
procedure BootstrapClient;
procedure PurgeExpiredTokens;

implementation

uses
  DateUtils, DFe.Db, DFe.Utils, DFe.Config, DFe.Log;

function HasScope(const Scopes, Scope: string): Boolean;
begin
  Result := (Scope = '') or (Pos(' ' + Scope + ' ', ' ' + Scopes + ' ') > 0);
end;

function ClientAllowed(const ClientId: string): Boolean;
begin
  Result := (Config.AllowedClientIds.Count = 0) or (Config.AllowedClientIds.IndexOf(ClientId) >= 0);
end;

function NormalizeScopes(const S: string): string;
var
  Parts: TStringArray;
  P: string;
  L: TStringList;
begin
  L := TStringList.Create;
  try
    L.Duplicates := dupIgnore;
    L.Sorted := True;
    Parts := S.Split([' ', ',', #9]);
    for P in Parts do
      if Trim(P) <> '' then
        L.Add(LowerCase(Trim(P)));
    L.Sorted := False;
    L.Delimiter := ' ';
    Result := StringReplace(L.DelimitedText, '"', '', [rfReplaceAll]);
  finally
    L.Free;
  end;
end;

procedure TokenError(Res: THttpResponse; Status: Integer; const Code, Desc: string);
begin
  Res.SendJSON(TJSONObject.Create(['error', Code, 'error_description', Desc]), Status);
end;

procedure ParseForm(const Body: string; L: TStringList);
var
  Parts: TStringArray;
  P: string;
  I: Integer;
begin
  Parts := Body.Split(['&']);
  for P in Parts do
  begin
    I := Pos('=', P);
    if I > 0 then
      L.Values[UrlDecode(Copy(P, 1, I - 1))] := UrlDecode(Copy(P, I + 1, MaxInt));
  end;
end;

procedure HandleToken(Req: THttpRequest; Res: THttpResponse);
var
  Form: TStringList;
  ClientId, Secret, Scope, Granted, Auth, Decoded, Token: string;
  Client: TJSONObject;
  Requested: TStringArray;
  S: string;
  I: Integer;
begin
  Form := TStringList.Create;
  try
    if Pos('application/json', Req.ContentType) > 0 then
    begin
      ClientId := JStr(Req.JSON, 'client_id');
      Secret := JStr(Req.JSON, 'client_secret');
      Scope := JStr(Req.JSON, 'scope');
      Form.Values['grant_type'] := JStr(Req.JSON, 'grant_type');
    end
    else
    begin
      ParseForm(Req.Body, Form);
      ClientId := Form.Values['client_id'];
      Secret := Form.Values['client_secret'];
      Scope := Form.Values['scope'];
    end;
    Auth := Req.Header('authorization');
    if (ClientId = '') and (Pos('basic ', LowerCase(Auth)) = 1) then
    begin
      Decoded := Base64Decode(Trim(Copy(Auth, 7, MaxInt)));
      I := Pos(':', Decoded);
      if I > 0 then
      begin
        ClientId := UrlDecode(Copy(Decoded, 1, I - 1));
        Secret := UrlDecode(Copy(Decoded, I + 1, MaxInt));
      end;
    end;
    if Form.Values['grant_type'] <> 'client_credentials' then
    begin
      TokenError(Res, 400, 'unsupported_grant_type', 'Use grant_type=client_credentials.');
      Exit;
    end;
    if (ClientId = '') or (Secret = '') then
    begin
      TokenError(Res, 401, 'invalid_client', 'client_id e client_secret são obrigatórios.');
      Exit;
    end;
    Client := Db.QueryOne('SELECT client_id, secret_hash, scopes, active FROM clients WHERE client_id = ?', [ClientId]);
    try
      if (Client = nil) or (Client.Integers['active'] <> 1) or
         not ConstantTimeEquals(SHA256Hex(Secret), Client.Strings['secret_hash']) then
      begin
        LogWarn('token recusado', ['client_id', ClientId, 'ip', Req.ClientIP]);
        TokenError(Res, 401, 'invalid_client', 'Credenciais do cliente inválidas.');
        Exit;
      end;
      if not ClientAllowed(ClientId) then
      begin
        TokenError(Res, 403, 'unauthorized_client', 'Cliente não autorizado nesta instância.');
        Exit;
      end;
      Granted := '';
      if Trim(Scope) = '' then
        Granted := Client.Strings['scopes']
      else
      begin
        Requested := NormalizeScopes(Scope).Split([' ']);
        for S in Requested do
        begin
          if S = '' then Continue;
          if not HasScope(Client.Strings['scopes'], S) then
          begin
            TokenError(Res, 400, 'invalid_scope', 'Escopo não permitido: ' + S);
            Exit;
          end;
          Granted := Trim(Granted + ' ' + S);
        end;
      end;
    finally
      Client.Free;
    end;
    Token := RandomToken(32);
    Db.Exec('INSERT INTO tokens (token_hash, client_id, scopes, expires_at, created_at) VALUES (?, ?, ?, ?, ?)',
      [SHA256Hex(Token), ClientId, Granted, DateTimeToUnix(Now, False) + Config.TokenTTL, NowISO]);
    LogInfo('token emitido', ['client_id', ClientId, 'scope', Granted, 'ip', Req.ClientIP]);
    Res.Headers.Add('Cache-Control: no-store');
    Res.SendJSON(TJSONObject.Create(['access_token', Token, 'token_type', 'Bearer',
      'expires_in', Config.TokenTTL, 'refresh_expires_in', 0, 'not-before-policy', 0,
      'scope', Granted]));
  finally
    Form.Free;
  end;
end;

function Authenticate(Req: THttpRequest; Res: THttpResponse): Boolean;
var
  Auth, Token: string;
  Row: TJSONObject;
begin
  Result := False;
  Auth := Req.Header('authorization');
  if Pos('bearer ', LowerCase(Auth)) <> 1 then
  begin
    Res.Headers.Add('WWW-Authenticate: Bearer');
    Res.SendError(401, 'unauthorized', 'Informe o token de acesso no cabeçalho Authorization: Bearer.');
    Exit;
  end;
  Token := Trim(Copy(Auth, 8, MaxInt));
  Row := Db.QueryOne(
    'SELECT t.client_id, t.scopes FROM tokens t JOIN clients c ON c.client_id = t.client_id ' +
    'WHERE t.token_hash = ? AND t.expires_at > ? AND c.active = 1',
    [SHA256Hex(Token), DateTimeToUnix(Now, False)]);
  try
    if Row = nil then
    begin
      Res.Headers.Add('WWW-Authenticate: Bearer error="invalid_token"');
      Res.SendError(401, 'invalid_token', 'Token de acesso inválido ou expirado.');
      Exit;
    end;
    Req.ClientId := Row.Strings['client_id'];
    Req.Scopes := Row.Strings['scopes'];
  finally
    Row.Free;
  end;
  if not ClientAllowed(Req.ClientId) then
  begin
    Res.SendError(403, 'forbidden', 'Cliente não autorizado nesta instância.');
    Exit;
  end;
  Result := True;
end;

function CreateClient(const ClientId, Name, Scopes: string; const Secret: string): string;
var
  Sc: string;
begin
  if Trim(ClientId) = '' then
    raise Exception.Create('client_id obrigatório');
  Result := Secret;
  if Result = '' then
    Result := RandomToken(32);
  Sc := NormalizeScopes(Scopes);
  if Sc = '' then
    Sc := AllScopes;
  Db.Exec('INSERT INTO clients (client_id, secret_hash, name, scopes, active, created_at, updated_at) ' +
    'VALUES (?, ?, ?, ?, 1, ?, ?) ON CONFLICT(client_id) DO UPDATE SET secret_hash = excluded.secret_hash, ' +
    'name = excluded.name, scopes = excluded.scopes, active = 1, updated_at = excluded.updated_at',
    [ClientId, SHA256Hex(Result), Name, Sc, NowISO, NowISO]);
end;

procedure SetClientSecret(const ClientId, Secret: string);
begin
  if Db.Exec('UPDATE clients SET secret_hash = ?, updated_at = ? WHERE client_id = ?',
    [SHA256Hex(Secret), NowISO, ClientId]) = 0 then
    raise Exception.Create('Cliente não encontrado: ' + ClientId);
  Db.Exec('DELETE FROM tokens WHERE client_id = ?', [ClientId]);
end;

procedure DeleteClient(const ClientId: string);
begin
  Db.Exec('DELETE FROM tokens WHERE client_id = ?', [ClientId]);
  if Db.Exec('DELETE FROM clients WHERE client_id = ?', [ClientId]) = 0 then
    raise Exception.Create('Cliente não encontrado: ' + ClientId);
end;

function ListClients: TJSONArray;
begin
  Result := Db.Query('SELECT client_id, name, scopes, active, created_at, updated_at FROM clients ORDER BY client_id', []);
end;

procedure BootstrapClient;
var
  Existing: string;
begin
  if (Config.BootstrapClientId = '') or (Config.BootstrapClientSecret = '') then Exit;
  if Length(Config.BootstrapClientSecret) < 24 then
    raise Exception.Create('DFE_CLIENT_SECRET deve ter ao menos 24 caracteres.');
  Existing := Db.QueryValue('SELECT secret_hash FROM clients WHERE client_id = ?', [Config.BootstrapClientId]);
  if Existing <> SHA256Hex(Config.BootstrapClientSecret) then
  begin
    CreateClient(Config.BootstrapClientId, 'bootstrap (.env)', Config.BootstrapClientScopes,
      Config.BootstrapClientSecret);
    if Existing <> '' then
      Db.Exec('DELETE FROM tokens WHERE client_id = ?', [Config.BootstrapClientId]);
    LogInfo('cliente OAuth configurado pelo ambiente', ['client_id', Config.BootstrapClientId]);
  end;
end;

procedure PurgeExpiredTokens;
begin
  Db.Exec('DELETE FROM tokens WHERE expires_at < ?', [DateTimeToUnix(Now, False)]);
end;

end.
