{ A fake of the API for the tests of the desktop (docs/12 §8): an HTTP server on the loopback, in a
  thread, with the routes of the sign in, the session and the stores, answering as the real API does
  (problem+json, rotating refresh tokens). }
unit testFakeApi;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, SyncObjs, fphttpserver;

type
  TFakeApi = class
  private
    FServer: TFPHttpServer;
    FThread: TThread;
    FPort: Word;
    FLock: TCriticalSection;
    FAccess: TStringList;   // the access tokens it takes
    FRefresh: string;       // the one refresh token it takes
    FSerial: Integer;
    FRefreshes: Integer;
    FRefuseRefresh: Boolean;
    procedure Handle(Sender: TObject; var ARequest: TFPHTTPConnectionRequest; var AResponse: TFPHTTPConnectionResponse);
    function Issue(const Company: string): string;
    function Authorized(ARequest: TFPHTTPConnectionRequest): Boolean;
  public
    constructor Create;
    destructor Destroy; override;
    function Url: string;
    { The access tokens issued so far stop being valid (as when they expire). }
    procedure ExpireAccess;
    property Refreshes: Integer read FRefreshes;
    property RefuseRefresh: Boolean read FRefuseRefresh write FRefuseRefresh;
    property CurrentRefresh: string read FRefresh;
  end;

implementation

uses
  fpjson, jsonparser, ssockets;

type
  { The server, bound to the loopback only (no firewall prompt, nothing reachable from outside). }
  TLoopbackServer = class(TFPHttpServer)
  public
    property Address;
  end;

  TServerThread = class(TThread)
  private
    FServer: TFPHttpServer;
  protected
    procedure Execute; override;
  public
    constructor Create(AServer: TFPHttpServer);
  end;

constructor TServerThread.Create(AServer: TFPHttpServer);
begin
  FServer := AServer;
  FreeOnTerminate := False;
  inherited Create(False);
end;

procedure TServerThread.Execute;
begin
  try
    FServer.Active := True;
  except
    // Stopped
  end;
end;

constructor TFakeApi.Create;
begin
  FLock := TCriticalSection.Create;
  FAccess := TStringList.Create;
  FPort := 41000 + Random(8000);
  FServer := TLoopbackServer.Create(nil);
  TLoopbackServer(FServer).Address := '127.0.0.1';
  FServer.Port := FPort;
  FServer.Threaded := False;
  FServer.OnRequest := @Handle;
  FThread := TServerThread.Create(FServer);
  Sleep(200);
end;

destructor TFakeApi.Destroy;
begin
  // Stopping only marks the loop to end: a last connection wakes the accept that blocks it
  FServer.Active := False;
  try
    TInetSocket.Create('127.0.0.1', FPort).Free;
  except
    // Already gone
  end;
  FThread.Terminate;
  FThread.WaitFor;
  FThread.Free;
  FServer.Free;
  FAccess.Free;
  FLock.Free;
  inherited Destroy;
end;

function TFakeApi.Url: string;
begin
  Result := Format('http://127.0.0.1:%d/v1', [FPort]);
end;

procedure TFakeApi.ExpireAccess;
begin
  FLock.Enter;
  try
    FAccess.Clear;
  finally
    FLock.Leave;
  end;
end;

function TFakeApi.Issue(const Company: string): string;
var
  Auth: TJSONObject;
  Access: string;
begin
  FLock.Enter;
  try
    Inc(FSerial);
    Access := Format('a%d', [FSerial]);
    FRefresh := Format('r%d', [FSerial]);
    FAccess.Add(Access);
  finally
    FLock.Leave;
  end;
  Auth := TJSONObject.Create([
    'accessToken', Access,
    'refreshToken', FRefresh,
    'user', TJSONObject.Create(['id', 'u1', 'name', 'Helena Duarte', 'email', 'dono@loja.test']),
    'company', TJSONObject.Create(['id', Company, 'cnpj', Company, 'tradeName', 'Loja ' + Company]),
    'roles', TJSONArray.Create(['owner']),
    'permissions', TJSONArray.Create(['*']),
    'companies', TJSONArray.Create([
      TJSONObject.Create(['tenantId', '11222333000181', 'tradeName', 'Loja 11222333000181']),
      TJSONObject.Create(['tenantId', '44555666000172', 'tradeName', 'Loja 44555666000172'])])]);
  try
    Result := Auth.AsJSON;
  finally
    Auth.Free;
  end;
end;

function TFakeApi.Authorized(ARequest: TFPHTTPConnectionRequest): Boolean;
var
  Header: string;
begin
  Header := ARequest.Authorization;
  FLock.Enter;
  try
    Result := (Copy(Header, 1, 7) = 'Bearer ') and (FAccess.IndexOf(Copy(Header, 8, MaxInt)) >= 0);
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.Handle(Sender: TObject; var ARequest: TFPHTTPConnectionRequest; var AResponse: TFPHTTPConnectionResponse);
var
  Body: TJSONData;
  Path: string;

  procedure Answer(Status: Integer; const Json: string);
  begin
    AResponse.Code := Status;
    AResponse.ContentType := 'application/json';
    AResponse.Content := Json;
  end;

  procedure Problem(Status: Integer; const Code, Detail: string);
  begin
    Answer(Status, Format('{"status":%d,"code":"%s","detail":"%s","requestId":"req-1"}', [Status, Code, Detail]));
    AResponse.ContentType := 'application/problem+json';
  end;

  function Field(const Name: string): string;
  begin
    Result := '';
    if Body is TJSONObject then
      Result := TJSONObject(Body).Get(Name, '');
  end;

begin
  Path := ARequest.URI;
  Body := nil;
  try
    if ARequest.Content <> '' then
      Body := GetJSON(ARequest.Content);
    if Path = '/v1/auth/signin' then
    begin
      if Field('email') = 'mfa@loja.test' then
        Answer(200, '{"mfaRequired":true,"challenge":"c1","challengeExpiresAt":"2030-01-01T00:00:00Z"}')
      else if (Field('email') = 'dono@loja.test') and (Field('password') = 'senha123') then
        Answer(200, Issue('11222333000181'))
      else
        Problem(401, 'invalid_credentials', 'E-mail ou senha incorretos.');
    end
    else if Path = '/v1/auth/mfa/verify' then
    begin
      if (Field('challenge') = 'c1') and (Field('code') = '123456') then
        Answer(200, Issue('11222333000181'))
      else
        Problem(401, 'invalid_code', 'Código inválido.');
    end
    else if Path = '/v1/auth/refresh' then
    begin
      if FRefuseRefresh or (Field('refreshToken') <> FRefresh) then
        Problem(401, 'token_invalid', 'Sessão encerrada.')
      else
      begin
        InterLockedIncrement(FRefreshes);
        Answer(200, Issue('11222333000181'));
      end;
    end
    else if not Authorized(ARequest) then
      Problem(401, 'token_expired', 'O token venceu.')
    else if Path = '/v1/auth/switch-tenant' then
      Answer(200, Issue(Field('tenantId')))
    else if Path = '/v1/auth/me' then
      Answer(200, '{"user":{"id":"u1","name":"Helena Duarte"},"permissions":["*"],"stores":[]}')
    else if Copy(Path, 1, 10) = '/v1/stores' then
    begin
      AResponse.SetCustomHeader('X-Total-Count', '3');
      Answer(200, '[{"id":"s1","name":"Loja Centro","active":true},{"id":"s2","name":"Loja Sul","active":true},' +
        '{"id":"s3","name":"Loja Fechada","active":false}]');
    end
    else if Path = '/v1/auth/signout' then
      Answer(204, '')
    else
      Problem(404, 'not_found', 'Rota inexistente.');
  finally
    Body.Free;
  end;
end;

initialization
  Randomize;

end.
