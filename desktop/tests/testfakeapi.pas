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
    // The sync (docs/12 §3): the feed of changes, its scope, what was posted and how to fail
    FFeed: TStringList;
    FScope: string;
    FPosts: TStringList;
    FFailures: TStringList;
    FEvents: string;
    FEventsServed: Integer;
    FHang: Boolean;
    FChangesServed: Integer;
    // The files it serves, as GitHub the releases (path=content), and its redirects (path=url)
    FFiles: TStringList;
    FRedirects: TStringList;
    procedure Changes(ARequest: TFPHTTPConnectionRequest; AResponse: TFPHTTPConnectionResponse);
    procedure Posted(const Path: string; ARequest: TFPHTTPConnectionRequest; AResponse: TFPHTTPConnectionResponse);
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
    { A change in the feed: op upsert with the record, or delete. }
    procedure AddChange(const Entity, Id, Data: string);
    procedure AddDelete(const Entity, Id: string);
    { The next POSTs answer these statuses, in order (then 201 again). }
    procedure FailNext(Status: Integer);
    { The kind and body of each POST, in order (kind=body). }
    function Posts: TStringList;
    { The cursors of another scope are refused with 410 from now on. }
    property Scope: string read FScope write FScope;
    { The body of GET /v1/sync/events (sent whole, then closed). }
    property Events: string read FEvents write FEvents;
    property EventsServed: Integer read FEventsServed;
    property ChangesServed: Integer read FChangesServed;
    { GET /v1/sync/events answers nothing while set (a stream that waits). }
    property Hang: Boolean read FHang write FHang;
    { GET Path answers Data (no token), as a file of a release. }
    procedure AddFile(const Path: string; const Data: RawByteString);
    { GET Path answers 302 to Target, as the latest/download links of GitHub. }
    procedure AddRedirect(const Path, Target: string);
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
  FFeed := TStringList.Create;
  FPosts := TStringList.Create;
  FFiles := TStringList.Create;
  FRedirects := TStringList.Create;
  FFailures := TStringList.Create;
  FScope := 's1';
  FEvents := 'retry: 5000' + #10 + ': ok' + #10#10;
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
  FFeed.Free;
  FPosts.Free;
  FFiles.Free;
  FRedirects.Free;
  FFailures.Free;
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

procedure TFakeApi.AddChange(const Entity, Id, Data: string);
begin
  FLock.Enter;
  try
    FFeed.Add(Format('{"entity":"%s","op":"upsert","id":"%s","data":%s}', [Entity, Id, Data]));
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.AddDelete(const Entity, Id: string);
begin
  FLock.Enter;
  try
    FFeed.Add(Format('{"entity":"%s","op":"delete","id":"%s"}', [Entity, Id]));
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.FailNext(Status: Integer);
begin
  FLock.Enter;
  try
    FFailures.Add(IntToStr(Status));
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.AddFile(const Path: string; const Data: RawByteString);
begin
  FLock.Enter;
  try
    FFiles.Values[Path] := Data;
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.AddRedirect(const Path, Target: string);
begin
  FLock.Enter;
  try
    FRedirects.Values[Path] := Target;
  finally
    FLock.Leave;
  end;
end;

function TFakeApi.Posts: TStringList;
begin
  Result := FPosts;
end;

function QueryValue(const Query, Name: string): string;
var
  Part: string;
begin
  Result := '';
  for Part in Query.Split(['&']) do
    if Copy(Part, 1, Length(Name) + 1) = Name + '=' then
      Exit(Copy(Part, Length(Name) + 2, MaxInt));
end;

procedure TFakeApi.Changes(ARequest: TFPHTTPConnectionRequest; AResponse: TFPHTTPConnectionResponse);
var
  Query, Since, Page: string;
  From, Limit, I: Integer;
begin
  // The cursor is scope:position, as opaque to the app as the real one
  Query := Copy(ARequest.URI, Pos('?', ARequest.URI) + 1, MaxInt);
  Since := StringReplace(QueryValue(Query, 'since'), '%3A', ':', [rfReplaceAll, rfIgnoreCase]);
  Limit := StrToIntDef(QueryValue(Query, 'limit'), 500);
  FLock.Enter;
  try
    InterLockedIncrement(FChangesServed);
    From := 0;
    if Since <> '' then
    begin
      if Copy(Since, 1, Pos(':', Since) - 1) <> FScope then
      begin
        AResponse.Code := 410;
        AResponse.ContentType := 'application/problem+json';
        AResponse.Content := '{"status":410,"code":"sync_reset","detail":"Carregue tudo de novo."}';
        Exit;
      end;
      From := StrToInt(Copy(Since, Pos(':', Since) + 1, MaxInt));
    end;
    Page := '';
    I := From;
    while (I < FFeed.Count) and (I < From + Limit) do
    begin
      if Page <> '' then
        Page := Page + ',';
      Page := Page + FFeed[I];
      Inc(I);
    end;
    AResponse.Code := 200;
    AResponse.ContentType := 'application/json';
    AResponse.Content := Format('{"cursor":"%s:%d","more":%s,"scope":"%s","changes":[%s]}',
      [FScope, I, BoolToStr(I < FFeed.Count, 'true', 'false'), FScope, Page]);
  finally
    FLock.Leave;
  end;
end;

procedure TFakeApi.Posted(const Path: string; ARequest: TFPHTTPConnectionRequest; AResponse: TFPHTTPConnectionResponse);
var
  Status: Integer;
  Body: TJSONObject;
begin
  FLock.Enter;
  try
    Status := 201;
    if FFailures.Count > 0 then
    begin
      Status := StrToInt(FFailures[0]);
      FFailures.Delete(0);
    end;
    if Status <> 201 then
    begin
      AResponse.Code := Status;
      AResponse.ContentType := 'application/problem+json';
      AResponse.Content := Format('{"status":%d,"code":"refused","detail":"Recusado %d.",' +
        '"errors":{"items":["Sem estoque."]}}', [Status, Status]);
      Exit;
    end;
    FPosts.Add(Copy(Path, 5, MaxInt) + '=' + ARequest.Content);
    // The API gives the final code
    Body := TJSONObject(GetJSON(ARequest.Content));
    try
      Body.Delete('code');
      Body.Add('code', Format('V-%d', [FPosts.Count]));
      AResponse.Code := 201;
      AResponse.ContentType := 'application/json';
      AResponse.Content := Body.AsJSON;
    finally
      Body.Free;
    end;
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
  I: Integer;
  Raw: RawByteString;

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
    FLock.Enter;
    try
      I := FRedirects.IndexOfName(Path);
      if I >= 0 then
      begin
        AResponse.Code := 302;
        AResponse.Location := FRedirects.ValueFromIndex[I];
        Exit;
      end;
      I := FFiles.IndexOfName(Path);
      if I >= 0 then
      begin
        AResponse.Code := 200;
        AResponse.ContentType := 'application/octet-stream';
        // The bytes as they are (Content goes through a TStrings, which changes the line breaks)
        Raw := FFiles.ValueFromIndex[I];
        AResponse.ContentStream := TMemoryStream.Create;
        AResponse.FreeContentStream := True;
        if Raw <> '' then
          AResponse.ContentStream.WriteBuffer(Raw[1], Length(Raw));
        AResponse.ContentStream.Position := 0;
        AResponse.ContentLength := Length(Raw);
        Exit;
      end;
      // Outside the API, a file that is not there (as GitHub)
      if Copy(Path, 1, 4) <> '/v1/' then
      begin
        Problem(404, 'not_found', 'Arquivo inexistente.');
        Exit;
      end;
    finally
      FLock.Leave;
    end;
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
    else if Copy(Path, 1, 16) = '/v1/sync/changes' then
      Changes(ARequest, AResponse)
    else if Path = '/v1/sync/events' then
    begin
      InterLockedIncrement(FEventsServed);
      while FHang do
        Sleep(20);
      AResponse.Code := 200;
      AResponse.ContentType := 'text/event-stream';
      AResponse.Content := FEvents;
    end
    else if (ARequest.Method = 'POST') and ((Path = '/v1/sales-orders') or (Path = '/v1/service-orders') or
      (Path = '/v1/partners')) then
      Posted(Path, ARequest, AResponse)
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
