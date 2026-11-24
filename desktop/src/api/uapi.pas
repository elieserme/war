{ The client of the API (docs/12 §1, 02 §8): JSON in and out, the access token as Bearer, and on a
  401 of an expired token one refresh (shared by the threads: the first refreshes, the others wait
  and use the new token) and the request again. A failure of the API is an EApiError with the code
  of the problem+json; no connection is an ENetworkError, which the app treats as "offline". }
unit uApi;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, SyncObjs, fpjson;

type
  { A problem+json of the API (02 §8.2). }
  EApiError = class(Exception)
  private
    FStatus: Integer;
    FCode: string;
    FRequestId: string;
    FFields: TStringList;
  public
    constructor CreateProblem(AStatus: Integer; const Body: string);
    destructor Destroy; override;
    property Status: Integer read FStatus;
    property Code: string read FCode;
    property RequestId: string read FRequestId;
    { field=message, one per line, from "errors" (only in a validation error). }
    property Fields: TStringList read FFields;
  end;

  { No answer: no network, the server down, a timeout or a certificate refused. }
  ENetworkError = class(Exception);

  { The tokens of the session, shared by the threads of the app. }
  TTokens = class
  private
    FLock: TCriticalSection;
    FRefreshLock: TCriticalSection;
    FAccess, FRefresh: string;
    FOnChange: TNotifyEvent;
  public
    constructor Create;
    destructor Destroy; override;
    procedure SetTokens(const AAccess, ARefresh: string);
    procedure Clear;
    function Access: string;
    function Refresh: string;
    { Called (in the thread that refreshed) when the tokens change: the app keeps the refresh token. }
    property OnChange: TNotifyEvent read FOnChange write FOnChange;
  end;

  TApiClient = class
  private
    FBaseUrl: string;
    FTokens: TTokens;
    FLastTotal: Int64;
    FOnSessionEnded: TNotifyEvent;
    function Send(const Method, Path, Body, Token: string; out Status: Integer; out Headers: TStringList): string;
    function TryRefresh(const UsedToken: string): Boolean;
  public
    constructor Create(const ABaseUrl: string; ATokens: TTokens);
    { The answer (nil for 204), which the caller frees. Path is after the base (/auth/me). }
    function Call(const Method, Path: string; Body: TJSONData = nil; Auth: Boolean = True): TJSONData;
    function Get(const Path: string): TJSONData;
    function Post(const Path: string; Body: TJSONData; Auth: Boolean = True): TJSONData;
    { A new access token after UsedToken was refused (the stream of the events): False when the
      session is over or the API did not answer. }
    function RefreshAfter(const UsedToken: string): Boolean;
    { The X-Total-Count of the last list. }
    property LastTotal: Int64 read FLastTotal;
    property BaseUrl: string read FBaseUrl write FBaseUrl;
    property Tokens: TTokens read FTokens;
    { The refresh was refused: the session is over and the operator must sign in again. }
    property OnSessionEnded: TNotifyEvent read FOnSessionEnded write FOnSessionEnded;
  end;

{ The query string value, encoded. }
function UrlEncode(const S: string): string;

implementation

uses
  fphttpclient, jsonparser, uTls;

function UrlEncode(const S: string): string;
const
  Safe = ['A'..'Z', 'a'..'z', '0'..'9', '-', '_', '.', '~'];
var
  C: Char;
begin
  Result := '';
  for C in S do
    if C in Safe then
      Result := Result + C
    else
      Result := Result + '%' + IntToHex(Ord(C), 2);
end;

{ EApiError }

constructor EApiError.CreateProblem(AStatus: Integer; const Body: string);
var
  Data: TJSONData;
  Problem, Errors: TJSONObject;
  Messages: TJSONArray;
  Detail: string;
  I, J: Integer;
begin
  FStatus := AStatus;
  FFields := TStringList.Create;
  Detail := '';
  Data := nil;
  try
    try
      Data := GetJSON(Body);
    except
      Data := nil;
    end;
    if Data is TJSONObject then
    begin
      Problem := TJSONObject(Data);
      FCode := Problem.Get('code', '');
      FRequestId := Problem.Get('requestId', '');
      Detail := Problem.Get('detail', Problem.Get('title', ''));
      if Problem.Find('errors', Errors) then
        for I := 0 to Errors.Count - 1 do
          if Errors.Items[I] is TJSONArray then
          begin
            Messages := TJSONArray(Errors.Items[I]);
            for J := 0 to Messages.Count - 1 do
              FFields.Add(Errors.Names[I] + '=' + Messages.Strings[J]);
          end;
    end;
  finally
    Data.Free;
  end;
  if Detail = '' then
    Detail := Format('A API respondeu %d.', [AStatus]);
  inherited Create(Detail);
end;

destructor EApiError.Destroy;
begin
  FFields.Free;
  inherited Destroy;
end;

{ TTokens }

constructor TTokens.Create;
begin
  FLock := TCriticalSection.Create;
  FRefreshLock := TCriticalSection.Create;
end;

destructor TTokens.Destroy;
begin
  FLock.Free;
  FRefreshLock.Free;
  inherited Destroy;
end;

procedure TTokens.SetTokens(const AAccess, ARefresh: string);
begin
  FLock.Enter;
  try
    FAccess := AAccess;
    FRefresh := ARefresh;
  finally
    FLock.Leave;
  end;
  if Assigned(FOnChange) then
    FOnChange(Self);
end;

procedure TTokens.Clear;
begin
  SetTokens('', '');
end;

function TTokens.Access: string;
begin
  FLock.Enter;
  try
    Result := FAccess;
  finally
    FLock.Leave;
  end;
end;

function TTokens.Refresh: string;
begin
  FLock.Enter;
  try
    Result := FRefresh;
  finally
    FLock.Leave;
  end;
end;

{ TApiClient }

constructor TApiClient.Create(const ABaseUrl: string; ATokens: TTokens);
begin
  FBaseUrl := ABaseUrl;
  FTokens := ATokens;
end;

function TApiClient.Send(const Method, Path, Body, Token: string; out Status: Integer; out Headers: TStringList): string;
var
  Http: TFPHTTPClient;
  Response: TStringStream;
begin
  Headers := TStringList.Create;
  Http := NewHttpClient;
  Response := TStringStream.Create('');
  try
    Http.AddHeader('Accept', 'application/json');
    Http.AddHeader('User-Agent', 'decisao-desktop/1');
    if Token <> '' then
      Http.AddHeader('Authorization', 'Bearer ' + Token);
    if Body <> '' then
    begin
      Http.AddHeader('Content-Type', 'application/json');
      Http.RequestBody := TStringStream.Create(Body);
    end;
    try
      Http.HTTPMethod(Method, FBaseUrl + Path, Response, []);
    except
      on E: Exception do
        raise ENetworkError.CreateFmt('Sem conexão com a API (%s).', [E.Message]);
    end;
    Status := Http.ResponseStatusCode;
    Headers.Assign(Http.ResponseHeaders);
    Result := Response.DataString;
  finally
    Http.RequestBody.Free;
    Http.RequestBody := nil;
    Http.Free;
    Response.Free;
  end;
end;

function TApiClient.TryRefresh(const UsedToken: string): Boolean;
var
  Status: Integer;
  Headers: TStringList;
  Answer: string;
  Body: TJSONObject;
  Data: TJSONData;
begin
  FTokens.FRefreshLock.Enter;
  try
    // Another thread refreshed while this one waited: its token is the new one
    if (FTokens.Access <> '') and (FTokens.Access <> UsedToken) then
      Exit(True);
    if FTokens.Refresh = '' then
      Exit(False);
    Body := TJSONObject.Create(['refreshToken', FTokens.Refresh]);
    try
      Answer := Send('POST', '/auth/refresh', Body.AsJSON, '', Status, Headers);
    finally
      Body.Free;
    end;
    Headers.Free;
    if Status <> 200 then
    begin
      // Refused (revoked, expired, the password changed): the session is over. A 5xx is not.
      if (Status >= 400) and (Status < 500) then
      begin
        FTokens.Clear;
        if Assigned(FOnSessionEnded) then
          FOnSessionEnded(Self);
      end;
      Exit(False);
    end;
    Data := GetJSON(Answer);
    try
      FTokens.SetTokens(TJSONObject(Data).Get('accessToken', ''), TJSONObject(Data).Get('refreshToken', ''));
    finally
      Data.Free;
    end;
    Result := True;
  finally
    FTokens.FRefreshLock.Leave;
  end;
end;

function TApiClient.Call(const Method, Path: string; Body: TJSONData; Auth: Boolean): TJSONData;
var
  Status: Integer;
  Headers: TStringList;
  Text, Token, Payload, Total: string;
  Problem: EApiError;
begin
  Payload := '';
  if Body <> nil then
    Payload := Body.AsJSON;
  Token := '';
  if Auth then
  begin
    Token := FTokens.Access;
    if (Token = '') and not TryRefresh('') then
      raise EApiError.CreateProblem(401, '{"code":"unauthorized","detail":"A sessão terminou: entre de novo."}');
    Token := FTokens.Access;
  end;
  Text := Send(Method, Path, Payload, Token, Status, Headers);
  try
    if Auth and (Status = 401) then
    begin
      Problem := EApiError.CreateProblem(Status, Text);
      try
        if (Problem.Code = 'token_expired') or (Problem.Code = 'token_invalid') or (Problem.Code = 'unauthorized') then
          if TryRefresh(Token) then
          begin
            Headers.Free;
            Text := Send(Method, Path, Payload, FTokens.Access, Status, Headers);
          end;
      finally
        Problem.Free;
      end;
    end;
    if (Status < 200) or (Status >= 300) then
      raise EApiError.CreateProblem(Status, Text);
    Total := TFPHTTPClient.GetHeader(Headers, 'X-Total-Count');
    FLastTotal := StrToInt64Def(Trim(Total), -1);
  finally
    Headers.Free;
  end;
  if (Status = 204) or (Trim(Text) = '') then
    Exit(nil);
  Result := GetJSON(Text);
end;

function TApiClient.Get(const Path: string): TJSONData;
begin
  Result := Call('GET', Path);
end;

function TApiClient.RefreshAfter(const UsedToken: string): Boolean;
begin
  try
    Result := TryRefresh(UsedToken);
  except
    on ENetworkError do
      Result := False;
  end;
end;

function TApiClient.Post(const Path: string; Body: TJSONData; Auth: Boolean): TJSONData;
begin
  Result := Call('POST', Path, Body, Auth);
end;

end.
