{ Servidor HTTP/1.1 próprio, com pool de threads, keep-alive e TLS pela OpenSSL.

  - HTTPS com o certificado de origem (Cloudflare Origin CA ou outro).
  - Authenticated Origin Pulls: com DFE_AOP=true o handshake exige o
    certificado de cliente da Cloudflare (assinado pela CA de DFE_AOP_CA);
    sem ele a conexão é recusada antes de qualquer HTTP.
  - O handshake TLS acontece na thread do pool, nunca no laço de accept. }
unit DFe.Http;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, Sockets, BaseUnix, Unix, ctypes, DFe.OpenSSL;

type
  THttpRequest = class;
  THttpResponse = class;

  THandler = procedure(Req: THttpRequest; Res: THttpResponse);

  TMultipartPart = class
  public
    Name: string;
    FileName: string;
    ContentType: string;
    Data: RawByteString;
  end;

  THttpRequest = class
  private
    FHeaders: TStringList;
    FQuery: TStringList;
    FParams: TStringList;
    FParts: TList;
    FPartsParsed: Boolean;
    FJSON: TJSONObject;
    procedure ParseMultipart;
  public
    Method: string;
    RawTarget: string;
    Path: string;
    Version: string;
    Body: RawByteString;
    RemoteIP: string;
    ClientIP: string;
    IsTLS: Boolean;
    PeerVerified: Boolean;
    PeerSubject: string;
    RequestId: string;
    { preenchidos pela autenticação }
    ClientId: string;
    Scopes: string;
    StartedAt: QWord;
    constructor Create;
    destructor Destroy; override;
    function Header(const Name: string): string;
    function Q(const Name: string; const Def: string = ''): string;
    function QInt(const Name: string; Def: Int64): Int64;
    function QBool(const Name: string; Def: Boolean): Boolean;
    function HasQ(const Name: string): Boolean;
    function Param(const Name: string): string;
    { Corpo JSON (objeto); a requisição é dona do objeto }
    function JSON: TJSONObject;
    function Part(const Name: string): TMultipartPart;
    function ContentType: string;
    property Headers: TStringList read FHeaders;
    property Query: TStringList read FQuery;
    property Params: TStringList read FParams;
  end;

  THttpResponse = class
  public
    Status: Integer;
    Headers: TStringList;
    Body: RawByteString;
    ContentType: string;
    constructor Create;
    destructor Destroy; override;
    procedure SendJSON(Data: TJSONData; AStatus: Integer = 200; FreeData: Boolean = True);
    procedure SendText(const AText: RawByteString; const AContentType: string; AStatus: Integer = 200);
    procedure SendError(AStatus: Integer; const Code, Msg: string; Details: TStrings = nil);
    procedure NoContent;
  end;

  TRoute = record
    Method: string;
    Pattern: string;
    Segments: TStringArray;
    Handler: THandler;
    Public_: Boolean;
    Scope: string;
  end;

  TRouter = class
  private
    FRoutes: array of TRoute;
  public
    procedure Add(const Method, Pattern: string; Handler: THandler;
      const Scope: string = ''; IsPublic: Boolean = False);
    { 0 = achou; 404; 405 }
    function Match(Req: THttpRequest; out Route: TRoute): Integer;
    { as rotas registradas, na ordem (a documentação OpenAPI confere com elas) }
    function Count: Integer;
    function Item(I: Integer): TRoute;
  end;

  TDispatchProc = procedure(Req: THttpRequest; Res: THttpResponse);

  TListenerKind = (lkPlain, lkTLS);

  THttpServer = class;

  TListenerThread = class(TThread)
  private
    FServer: THttpServer;
    FSocket: cint;
    FKind: TListenerKind;
  protected
    procedure Execute; override;
  public
    constructor Create(AServer: THttpServer; ASocket: cint; AKind: TListenerKind);
  end;

  TWorkerThread = class(TThread)
  private
    FServer: THttpServer;
  protected
    procedure Execute; override;
  public
    constructor Create(AServer: THttpServer);
  end;

  TPendingConn = record
    Sock: cint;
    Kind: TListenerKind;
    Peer: string;
  end;

  THttpServer = class
  private
    FLock: TRTLCriticalSection;
    FQueue: array of TPendingConn;
    FQueueEvent: PRTLEvent;
    FListeners: TList;
    FWorkers: TList;
    FSockets: array of cint;
    FCtx: PSSL_CTX;
    FDispatch: TDispatchProc;
    FTimeoutMs: Integer;
    FMaxBody: Int64;
    FStopping: Boolean;
    function OpenListener(const Bind: string; Port: Integer): cint;
    procedure Enqueue(Sock: cint; Kind: TListenerKind; const Peer: string);
    function Dequeue(out C: TPendingConn): Boolean;
    procedure HandleConnection(const C: TPendingConn);
  public
    constructor Create(ADispatch: TDispatchProc; Threads, TimeoutMs: Integer; MaxBody: Int64);
    destructor Destroy; override;
    procedure ListenPlain(const Bind: string; Port: Integer);
    procedure ListenTLS(const Bind: string; Port: Integer; const CertFile, KeyFile: string;
      RequireClientCert: Boolean; const ClientCAFile: string);
    procedure Start;
    procedure Stop;
    property Stopping: Boolean read FStopping;
  end;

function StatusText(Code: Integer): string;
function UrlDecode(const S: string): string;
function UrlEncode(const S: string): string;
function ErrorJSON(const Code, Msg: string; Details: TStrings = nil): TJSONObject;

{ IP em lista de CIDRs/IPs (IPv4 e IPv6) }
function IPAllowed(const IP: string; List: TStrings): Boolean;

implementation

uses
  DFe.Log, DFe.Utils;

const
  CRLF = #13#10;
  MaxHeaderBytes = 64 * 1024;
  MaxKeepAliveRequests = 1000;

function StatusText(Code: Integer): string;
begin
  case Code of
    200: Result := 'OK';
    201: Result := 'Created';
    202: Result := 'Accepted';
    204: Result := 'No Content';
    301: Result := 'Moved Permanently';
    302: Result := 'Found';
    304: Result := 'Not Modified';
    400: Result := 'Bad Request';
    401: Result := 'Unauthorized';
    402: Result := 'Payment Required';
    403: Result := 'Forbidden';
    404: Result := 'Not Found';
    405: Result := 'Method Not Allowed';
    408: Result := 'Request Timeout';
    409: Result := 'Conflict';
    411: Result := 'Length Required';
    413: Result := 'Payload Too Large';
    415: Result := 'Unsupported Media Type';
    422: Result := 'Unprocessable Entity';
    429: Result := 'Too Many Requests';
    500: Result := 'Internal Server Error';
    501: Result := 'Not Implemented';
    502: Result := 'Bad Gateway';
    503: Result := 'Service Unavailable';
    504: Result := 'Gateway Timeout';
  else
    Result := 'Status';
  end;
end;

function HexVal(C: Char): Integer;
begin
  case C of
    '0'..'9': Result := Ord(C) - Ord('0');
    'a'..'f': Result := Ord(C) - Ord('a') + 10;
    'A'..'F': Result := Ord(C) - Ord('A') + 10;
  else
    Result := -1;
  end;
end;

function UrlDecode(const S: string): string;
var
  I: Integer;
begin
  Result := '';
  I := 1;
  while I <= Length(S) do
  begin
    if (S[I] = '%') and (I + 2 <= Length(S)) and (HexVal(S[I + 1]) >= 0) and (HexVal(S[I + 2]) >= 0) then
    begin
      Result := Result + Chr(HexVal(S[I + 1]) * 16 + HexVal(S[I + 2]));
      Inc(I, 3);
    end
    else if S[I] = '+' then
    begin
      Result := Result + ' ';
      Inc(I);
    end
    else
    begin
      Result := Result + S[I];
      Inc(I);
    end;
  end;
end;

function UrlEncode(const S: string): string;
var
  C: Char;
begin
  Result := '';
  for C in S do
    if C in ['A'..'Z', 'a'..'z', '0'..'9', '-', '_', '.', '~'] then
      Result := Result + C
    else
      Result := Result + '%' + IntToHex(Ord(C), 2);
end;

function ErrorJSON(const Code, Msg: string; Details: TStrings): TJSONObject;
var
  E: TJSONObject;
  A: TJSONArray;
  I: Integer;
begin
  Result := TJSONObject.Create;
  E := TJSONObject.Create;
  E.Strings['code'] := Code;
  E.Strings['message'] := Msg;
  A := TJSONArray.Create;
  if Details <> nil then
    for I := 0 to Details.Count - 1 do
      A.Add(TJSONObject.Create(['code', Code, 'message', Details[I]]));
  E.Add('errors', A);
  Result.Add('error', E);
end;

{ IP / CIDR }

type
  TIP16 = array[0..15] of Byte;

function ParseIP(const S: string; out IP: TIP16; out IsV4: Boolean): Boolean;
var
  A4: in_addr;
  A6: in6_addr;
  T: string;
begin
  FillChar(IP, SizeOf(IP), 0);
  T := S;
  if (Length(T) > 2) and (T[1] = '[') then
    T := Copy(T, 2, Length(T) - 2);
  IsV4 := Pos(':', T) = 0;
  if IsV4 then
  begin
    A4 := StrToNetAddr(T);
    Result := (A4.s_addr <> 0) or (T = '0.0.0.0');
    if not Result then Exit;
    IP[10] := $FF;
    IP[11] := $FF;
    Move(A4.s_addr, IP[12], 4);
  end
  else
  begin
    // IPv4 mapeado (::ffff:1.2.3.4)
    if (Pos('::ffff:', LowerCase(T)) = 1) and (Pos('.', T) > 0) then
      Exit(ParseIP(Copy(T, 8, MaxInt), IP, IsV4));
    A6 := StrToNetAddr6(T);
    Move(A6, IP[0], 16);
    Result := True;
  end;
end;

function IPAllowed(const IP: string; List: TStrings): Boolean;
var
  I, Bits, P, B: Integer;
  Net, Addr: TIP16;
  V4a, V4n: Boolean;
  Entry, Base: string;
begin
  Result := False;
  if not ParseIP(IP, Addr, V4a) then Exit;
  for I := 0 to List.Count - 1 do
  begin
    Entry := Trim(List[I]);
    P := Pos('/', Entry);
    if P > 0 then
    begin
      Base := Copy(Entry, 1, P - 1);
      Bits := StrToIntDef(Copy(Entry, P + 1, MaxInt), -1);
    end
    else
    begin
      Base := Entry;
      Bits := -1;
    end;
    if not ParseIP(Base, Net, V4n) then Continue;
    if Bits < 0 then
      Bits := 128
    else if V4n then
      Bits := Bits + 96;
    if Bits > 128 then Bits := 128;
    Result := True;
    for B := 0 to Bits - 1 do
      if ((Addr[B div 8] shr (7 - B mod 8)) and 1) <> ((Net[B div 8] shr (7 - B mod 8)) and 1) then
      begin
        Result := False;
        Break;
      end;
    if Result then Exit;
  end;
end;

{ THttpRequest }

constructor THttpRequest.Create;
begin
  FHeaders := TStringList.Create;
  FHeaders.NameValueSeparator := ':';
  FQuery := TStringList.Create;
  FParams := TStringList.Create;
  FParts := TList.Create;
  StartedAt := GetTickCount64;
end;

destructor THttpRequest.Destroy;
var
  I: Integer;
begin
  for I := 0 to FParts.Count - 1 do
    TObject(FParts[I]).Free;
  FParts.Free;
  FHeaders.Free;
  FQuery.Free;
  FParams.Free;
  FJSON.Free;
  inherited Destroy;
end;

function THttpRequest.Header(const Name: string): string;
begin
  Result := Trim(FHeaders.Values[LowerCase(Name)]);
end;

function THttpRequest.Q(const Name: string; const Def: string): string;
var
  I: Integer;
begin
  I := FQuery.IndexOfName(Name);
  if I < 0 then
    Result := Def
  else
    Result := FQuery.ValueFromIndex[I];
end;

function THttpRequest.HasQ(const Name: string): Boolean;
begin
  Result := FQuery.IndexOfName(Name) >= 0;
end;

function THttpRequest.QInt(const Name: string; Def: Int64): Int64;
begin
  Result := StrToInt64Def(Q(Name, ''), Def);
end;

function THttpRequest.QBool(const Name: string; Def: Boolean): Boolean;
var
  S: string;
begin
  S := LowerCase(Q(Name, ''));
  if S = '' then
    Result := Def
  else
    Result := (S = 'true') or (S = '1');
end;

function THttpRequest.Param(const Name: string): string;
begin
  Result := FParams.Values[Name];
end;

function THttpRequest.JSON: TJSONObject;
begin
  if FJSON = nil then
    FJSON := ParseJSONObject(Body);
  Result := FJSON;
end;

function THttpRequest.ContentType: string;
begin
  Result := LowerCase(Header('content-type'));
end;

procedure THttpRequest.ParseMultipart;
var
  CT, Boundary, Delim, Section, Head, Line, Disp: string;
  P, Q2, HeadEnd: Integer;
  Rest: RawByteString;
  MP: TMultipartPart;
  Lines: TStringArray;
  L: string;

  function AttrValue(const S, Attr: string): string;
  var
    I, J: Integer;
  begin
    Result := '';
    I := Pos(LowerCase(Attr) + '=', LowerCase(S));
    if I = 0 then Exit;
    I := I + Length(Attr) + 1;
    if (I <= Length(S)) and (S[I] = '"') then
    begin
      J := I + 1;
      while (J <= Length(S)) and (S[J] <> '"') do Inc(J);
      Result := Copy(S, I + 1, J - I - 1);
    end
    else
    begin
      J := I;
      while (J <= Length(S)) and not (S[J] in [';', ' ']) do Inc(J);
      Result := Copy(S, I, J - I);
    end;
  end;

begin
  FPartsParsed := True;
  CT := Header('content-type');
  if Pos('multipart/form-data', LowerCase(CT)) = 0 then Exit;
  Boundary := AttrValue(CT, 'boundary');
  if Boundary = '' then Exit;
  Delim := '--' + Boundary;
  Rest := Body;
  P := Pos(Delim, Rest);
  if P = 0 then Exit;
  Rest := Copy(Rest, P + Length(Delim), MaxInt);
  while True do
  begin
    if Copy(Rest, 1, 2) = '--' then Break; // fim
    if Copy(Rest, 1, 2) = CRLF then
      Delete(Rest, 1, 2);
    Q2 := Pos(CRLF + Delim, Rest);
    if Q2 = 0 then Break;
    Section := Copy(Rest, 1, Q2 - 1);
    Rest := Copy(Rest, Q2 + 2 + Length(Delim), MaxInt);
    HeadEnd := Pos(CRLF + CRLF, Section);
    if HeadEnd = 0 then Continue;
    Head := Copy(Section, 1, HeadEnd - 1);
    MP := TMultipartPart.Create;
    MP.Data := Copy(Section, HeadEnd + 4, MaxInt);
    Lines := Head.Split([CRLF]);
    for L in Lines do
    begin
      Line := L;
      if Pos('content-disposition:', LowerCase(Line)) = 1 then
      begin
        Disp := Copy(Line, 21, MaxInt);
        MP.Name := AttrValue(Disp, 'name');
        MP.FileName := AttrValue(Disp, 'filename');
      end
      else if Pos('content-type:', LowerCase(Line)) = 1 then
        MP.ContentType := Trim(Copy(Line, 14, MaxInt));
    end;
    FParts.Add(MP);
  end;
end;

function THttpRequest.Part(const Name: string): TMultipartPart;
var
  I: Integer;
begin
  if not FPartsParsed then
    ParseMultipart;
  for I := 0 to FParts.Count - 1 do
    if SameText(TMultipartPart(FParts[I]).Name, Name) then
      Exit(TMultipartPart(FParts[I]));
  Result := nil;
end;

{ THttpResponse }

constructor THttpResponse.Create;
begin
  Status := 200;
  Headers := TStringList.Create;
  Headers.NameValueSeparator := ':';
  ContentType := 'application/json; charset=utf-8';
end;

destructor THttpResponse.Destroy;
begin
  Headers.Free;
  inherited Destroy;
end;

procedure THttpResponse.SendJSON(Data: TJSONData; AStatus: Integer; FreeData: Boolean);
begin
  try
    Status := AStatus;
    ContentType := 'application/json; charset=utf-8';
    Body := Data.FormatJSON([foSingleLineArray, foSingleLineObject, foSkipWhiteSpace]);
  finally
    if FreeData then
      Data.Free;
  end;
end;

procedure THttpResponse.SendText(const AText: RawByteString; const AContentType: string; AStatus: Integer);
begin
  Status := AStatus;
  ContentType := AContentType;
  Body := AText;
end;

procedure THttpResponse.SendError(AStatus: Integer; const Code, Msg: string; Details: TStrings);
begin
  SendJSON(ErrorJSON(Code, FixText(Msg), Details), AStatus);
end;

procedure THttpResponse.NoContent;
begin
  Status := 204;
  Body := '';
  ContentType := '';
end;

{ TRouter }

procedure TRouter.Add(const Method, Pattern: string; Handler: THandler;
  const Scope: string; IsPublic: Boolean);
var
  R: TRoute;
  P: string;
begin
  R.Method := UpperCase(Method);
  R.Pattern := Pattern;
  P := Pattern;
  while (P <> '') and (P[1] = '/') do Delete(P, 1, 1);
  R.Segments := P.Split(['/']);
  R.Handler := Handler;
  R.Scope := Scope;
  R.Public_ := IsPublic;
  SetLength(FRoutes, Length(FRoutes) + 1);
  FRoutes[High(FRoutes)] := R;
end;

function TRouter.Count: Integer;
begin
  Result := Length(FRoutes);
end;

function TRouter.Item(I: Integer): TRoute;
begin
  Result := FRoutes[I];
end;

function TRouter.Match(Req: THttpRequest; out Route: TRoute): Integer;
var
  Segs: TStringArray;
  P: string;
  I, J: Integer;
  Ok, PathMatched: Boolean;
  Params: TStringList;
  Best: Integer;
  Score, BestScore: Integer;
begin
  P := Req.Path;
  while (P <> '') and (P[1] = '/') do Delete(P, 1, 1);
  while (P <> '') and (P[Length(P)] = '/') do Delete(P, Length(P), 1);
  Segs := P.Split(['/']);
  PathMatched := False;
  Best := -1;
  BestScore := -1;
  Params := TStringList.Create;
  try
    for I := 0 to High(FRoutes) do
    begin
      if Length(FRoutes[I].Segments) <> Length(Segs) then Continue;
      Ok := True;
      Score := 0;
      for J := 0 to High(Segs) do
      begin
        if (FRoutes[I].Segments[J] <> '') and (FRoutes[I].Segments[J][1] = '{') then
          Continue;
        if FRoutes[I].Segments[J] <> Segs[J] then
        begin
          Ok := False;
          Break;
        end;
        Inc(Score); // segmentos literais vencem parâmetros (ex.: /nfe/eventos antes de /nfe/{id})
      end;
      if not Ok then Continue;
      PathMatched := True;
      if (FRoutes[I].Method = Req.Method) or ((Req.Method = 'HEAD') and (FRoutes[I].Method = 'GET')) then
        if Score > BestScore then
        begin
          Best := I;
          BestScore := Score;
        end;
    end;
    if Best >= 0 then
    begin
      Route := FRoutes[Best];
      Req.Params.Clear;
      for J := 0 to High(Segs) do
        if (Route.Segments[J] <> '') and (Route.Segments[J][1] = '{') then
          Req.Params.Values[Copy(Route.Segments[J], 2, Length(Route.Segments[J]) - 2)] := UrlDecode(Segs[J]);
      Exit(0);
    end;
    if PathMatched then
      Result := 405
    else
      Result := 404;
  finally
    Params.Free;
  end;
end;

{ Transporte: socket simples ou TLS }

type
  TConnIO = class
  public
    Sock: cint;
    SSL: PSSL;
    Buf: RawByteString;
    Closed: Boolean;
    function ReadSome: Boolean;
    function WriteAll(const Data: RawByteString): Boolean;
  end;

function TConnIO.ReadSome: Boolean;
var
  Tmp: array[0..16383] of Byte;
  N, Err: cint;
  S: RawByteString;
begin
  Result := False;
  if Closed then Exit;
  if SSL <> nil then
  begin
    N := SSL_read(SSL, @Tmp[0], SizeOf(Tmp));
    if N <= 0 then
    begin
      Err := SSL_get_error(SSL, N);
      if Err <> SSL_ERROR_ZERO_RETURN then
        ERR_clear_error;
      Closed := True;
      Exit;
    end;
  end
  else
  begin
    N := fpRecv(Sock, @Tmp[0], SizeOf(Tmp), 0);
    if N <= 0 then
    begin
      Closed := True;
      Exit;
    end;
  end;
  SetString(S, PAnsiChar(@Tmp[0]), N);
  Buf := Buf + S;
  Result := True;
end;

function TConnIO.WriteAll(const Data: RawByteString): Boolean;
var
  Sent, N: Integer;
begin
  Result := False;
  Sent := 0;
  while Sent < Length(Data) do
  begin
    if SSL <> nil then
      N := SSL_write(SSL, @Data[Sent + 1], Length(Data) - Sent)
    else
      N := fpSend(Sock, @Data[Sent + 1], Length(Data) - Sent, MSG_NOSIGNAL);
    if N <= 0 then
    begin
      if SSL <> nil then ERR_clear_error;
      Closed := True;
      Exit;
    end;
    Inc(Sent, N);
  end;
  Result := True;
end;

{ Threads }

constructor TListenerThread.Create(AServer: THttpServer; ASocket: cint; AKind: TListenerKind);
begin
  FServer := AServer;
  FSocket := ASocket;
  FKind := AKind;
  FreeOnTerminate := False;
  inherited Create(False);
end;

procedure TListenerThread.Execute;
var
  Addr: TSockAddr;
  Addr6: TInetSockAddr6;
  Len: TSockLen;
  C: cint;
  Peer: string;
begin
  while not Terminated and not FServer.Stopping do
  begin
    Len := SizeOf(Addr6);
    FillChar(Addr6, SizeOf(Addr6), 0);
    C := fpAccept(FSocket, @Addr6, @Len);
    if C < 0 then
    begin
      if FServer.Stopping then Break;
      Sleep(5);
      Continue;
    end;
    Move(Addr6, Addr, SizeOf(Addr));
    if Addr6.sin6_family = AF_INET6 then
      Peer := NetAddrToStr6(Addr6.sin6_addr)
    else
      Peer := NetAddrToStr(Addr.sin_addr);
    if (Pos('::ffff:', LowerCase(Peer)) = 1) then
      Peer := Copy(Peer, 8, MaxInt);
    FServer.Enqueue(C, FKind, Peer);
  end;
end;

constructor TWorkerThread.Create(AServer: THttpServer);
begin
  FServer := AServer;
  FreeOnTerminate := False;
  inherited Create(False);
end;

procedure TWorkerThread.Execute;
var
  C: TPendingConn;
begin
  MaskFPUExceptions;
  while not Terminated do
  begin
    if FServer.Dequeue(C) then
    begin
      try
        FServer.HandleConnection(C);
      except
        on E: Exception do
          LogError('falha na conexão', ['error', E.Message]);
      end;
    end
    else if FServer.Stopping then
      Break;
  end;
end;

{ THttpServer }

constructor THttpServer.Create(ADispatch: TDispatchProc; Threads, TimeoutMs: Integer; MaxBody: Int64);
var
  I: Integer;
begin
  InitCriticalSection(FLock);
  FQueueEvent := RTLEventCreate;
  FDispatch := ADispatch;
  FTimeoutMs := TimeoutMs;
  FMaxBody := MaxBody;
  FListeners := TList.Create;
  FWorkers := TList.Create;
  if Threads < 2 then Threads := 2;
  for I := 1 to Threads do
    FWorkers.Add(nil);
  FWorkers.Count := Threads;
  FpSignal(SIGPIPE, SignalHandler(SIG_IGN));
end;

destructor THttpServer.Destroy;
var
  I: Integer;
begin
  Stop;
  for I := 0 to FListeners.Count - 1 do
    TObject(FListeners[I]).Free;
  for I := 0 to FWorkers.Count - 1 do
    TObject(FWorkers[I]).Free;
  FListeners.Free;
  FWorkers.Free;
  if FCtx <> nil then
    SSL_CTX_free(FCtx);
  RTLEventDestroy(FQueueEvent);
  DoneCriticalSection(FLock);
  inherited Destroy;
end;

function THttpServer.OpenListener(const Bind: string; Port: Integer): cint;
var
  Addr6: TInetSockAddr6;
  Addr: TInetSockAddr;
  One, Zero: cint;
  V6: Boolean;
begin
  V6 := (Bind = '::') or (Pos(':', Bind) > 0);
  if V6 then
    Result := fpSocket(AF_INET6, SOCK_STREAM, 0)
  else
    Result := fpSocket(AF_INET, SOCK_STREAM, 0);
  if Result < 0 then
    raise Exception.Create('socket() falhou');
  One := 1;
  fpSetSockOpt(Result, SOL_SOCKET, SO_REUSEADDR, @One, SizeOf(One));
  if V6 then
  begin
    Zero := 0;
    fpSetSockOpt(Result, IPPROTO_IPV6, IPV6_V6ONLY, @Zero, SizeOf(Zero));
    FillChar(Addr6, SizeOf(Addr6), 0);
    Addr6.sin6_family := AF_INET6;
    Addr6.sin6_port := htons(Port);
    Addr6.sin6_addr := StrToNetAddr6(Bind);
    if fpBind(Result, @Addr6, SizeOf(Addr6)) <> 0 then
      raise Exception.CreateFmt('Não foi possível escutar em [%s]:%d (errno %d)', [Bind, Port, SocketError]);
  end
  else
  begin
    FillChar(Addr, SizeOf(Addr), 0);
    Addr.sin_family := AF_INET;
    Addr.sin_port := htons(Port);
    Addr.sin_addr := StrToNetAddr(Bind);
    if fpBind(Result, @Addr, SizeOf(Addr)) <> 0 then
      raise Exception.CreateFmt('Não foi possível escutar em %s:%d (errno %d)', [Bind, Port, SocketError]);
  end;
  if fpListen(Result, 512) <> 0 then
    raise Exception.Create('listen() falhou');
  SetLength(FSockets, Length(FSockets) + 1);
  FSockets[High(FSockets)] := Result;
end;

procedure THttpServer.ListenPlain(const Bind: string; Port: Integer);
var
  S: cint;
begin
  S := OpenListener(Bind, Port);
  FListeners.Add(TListenerThread.Create(Self, S, lkPlain));
  LogInfo('HTTP escutando', ['bind', Bind, 'port', Port]);
end;

procedure THttpServer.ListenTLS(const Bind: string; Port: Integer; const CertFile, KeyFile: string;
  RequireClientCert: Boolean; const ClientCAFile: string);
var
  S: cint;
begin
  OPENSSL_init_ssl(0, nil);
  FCtx := SSL_CTX_new(TLS_server_method);
  if FCtx = nil then
    raise Exception.Create('SSL_CTX_new: ' + OpenSSLLastError);
  SSL_CTX_ctrl(FCtx, SSL_CTRL_SET_MIN_PROTO_VERSION, TLS1_2_VERSION, nil);
  SSL_CTX_ctrl(FCtx, SSL_CTRL_OPTIONS, SSL_OP_NO_RENEGOTIATION, nil);
  if SSL_CTX_use_certificate_chain_file(FCtx, PAnsiChar(AnsiString(CertFile))) <> 1 then
    raise Exception.Create('Certificado TLS inválido (' + CertFile + '): ' + OpenSSLLastError);
  if SSL_CTX_use_PrivateKey_file(FCtx, PAnsiChar(AnsiString(KeyFile)), 1 {PEM}) <> 1 then
    raise Exception.Create('Chave TLS inválida (' + KeyFile + '): ' + OpenSSLLastError);
  if SSL_CTX_check_private_key(FCtx) <> 1 then
    raise Exception.Create('A chave TLS não corresponde ao certificado: ' + OpenSSLLastError);
  if RequireClientCert then
  begin
    if (ClientCAFile = '') or not FileExists(ClientCAFile) then
      raise Exception.Create('DFE_AOP=true exige DFE_AOP_CA com a CA do Authenticated Origin Pulls.');
    if SSL_CTX_load_verify_locations(FCtx, PAnsiChar(AnsiString(ClientCAFile)), nil) <> 1 then
      raise Exception.Create('CA do AOP inválida (' + ClientCAFile + '): ' + OpenSSLLastError);
    SSL_CTX_set_verify(FCtx, SSL_VERIFY_PEER or SSL_VERIFY_FAIL_IF_NO_PEER_CERT, nil);
    SSL_CTX_set_verify_depth(FCtx, 4);
  end
  else
    SSL_CTX_set_verify(FCtx, SSL_VERIFY_NONE, nil);
  S := OpenListener(Bind, Port);
  FListeners.Add(TListenerThread.Create(Self, S, lkTLS));
  LogInfo('HTTPS escutando', ['bind', Bind, 'port', Port, 'aop', RequireClientCert]);
end;

procedure THttpServer.Start;
var
  I: Integer;
begin
  for I := 0 to FWorkers.Count - 1 do
    FWorkers[I] := TWorkerThread.Create(Self);
end;

procedure THttpServer.Stop;
var
  I: Integer;
begin
  if FStopping then Exit;
  FStopping := True;
  for I := 0 to High(FSockets) do
  begin
    fpShutdown(FSockets[I], SHUT_RDWR);
    CloseSocket(FSockets[I]);
  end;
  for I := 0 to FWorkers.Count - 1 do
    RTLEventSetEvent(FQueueEvent);
  for I := 0 to FListeners.Count - 1 do
    TThread(FListeners[I]).WaitFor;
  for I := 0 to FWorkers.Count - 1 do
    if FWorkers[I] <> nil then
    begin
      RTLEventSetEvent(FQueueEvent);
      TThread(FWorkers[I]).Terminate;
      TThread(FWorkers[I]).WaitFor;
    end;
end;

procedure THttpServer.Enqueue(Sock: cint; Kind: TListenerKind; const Peer: string);
var
  C: TPendingConn;
begin
  C.Sock := Sock;
  C.Kind := Kind;
  C.Peer := Peer;
  EnterCriticalSection(FLock);
  try
    if Length(FQueue) > 4096 then
    begin
      CloseSocket(Sock); // sobrecarga
      Exit;
    end;
    SetLength(FQueue, Length(FQueue) + 1);
    FQueue[High(FQueue)] := C;
  finally
    LeaveCriticalSection(FLock);
  end;
  RTLEventSetEvent(FQueueEvent);
end;

function THttpServer.Dequeue(out C: TPendingConn): Boolean;
begin
  Result := False;
  while not FStopping do
  begin
    EnterCriticalSection(FLock);
    try
      if Length(FQueue) > 0 then
      begin
        C := FQueue[0];
        Delete(FQueue, 0, 1);
        if Length(FQueue) > 0 then
          RTLEventSetEvent(FQueueEvent);
        Exit(True);
      end;
    finally
      LeaveCriticalSection(FLock);
    end;
    RTLEventWaitFor(FQueueEvent, 1000);
  end;
end;

procedure SetSockTimeout(Sock: cint; Ms: Integer);
var
  TV: TTimeVal;
  One: cint;
begin
  TV.tv_sec := Ms div 1000;
  TV.tv_usec := (Ms mod 1000) * 1000;
  fpSetSockOpt(Sock, SOL_SOCKET, SO_RCVTIMEO, @TV, SizeOf(TV));
  fpSetSockOpt(Sock, SOL_SOCKET, SO_SNDTIMEO, @TV, SizeOf(TV));
  One := 1;
  fpSetSockOpt(Sock, IPPROTO_TCP, TCP_NODELAY, @One, SizeOf(One));
end;

procedure ParseQuery(const QS: string; L: TStringList);
var
  Parts: TStringArray;
  P, K, V: string;
  I: Integer;
begin
  Parts := QS.Split(['&']);
  for P in Parts do
  begin
    if P = '' then Continue;
    I := Pos('=', P);
    if I > 0 then
    begin
      K := UrlDecode(Copy(P, 1, I - 1));
      V := UrlDecode(Copy(P, I + 1, MaxInt));
    end
    else
    begin
      K := UrlDecode(P);
      V := '';
    end;
    L.Add(K + '=' + V);
  end;
end;

procedure THttpServer.HandleConnection(const C: TPendingConn);
var
  IO: TConnIO;
  Req: THttpRequest;
  Res: THttpResponse;
  HeadEnd, I, P, Served: Integer;
  Head, Line, Name, Value, Out_, CL, TE: string;
  Lines: TStringArray;
  BodyLen: Int64;
  KeepAlive, HeadOnly: Boolean;
  Cert: PX509;
  SubjBuf: array[0..511] of AnsiChar;
  Verified: Boolean;
  Subject: string;

  function ReadUntilHeadEnd: Integer;
  begin
    Result := Pos(CRLF + CRLF, IO.Buf);
    while Result = 0 do
    begin
      if Length(IO.Buf) > MaxHeaderBytes then Exit(-1);
      if not IO.ReadSome then Exit(0);
      Result := Pos(CRLF + CRLF, IO.Buf);
    end;
  end;

  function ReadExact(N: Int64; out Data: RawByteString): Boolean;
  begin
    while Length(IO.Buf) < N do
      if not IO.ReadSome then Exit(False);
    Data := Copy(IO.Buf, 1, N);
    Delete(IO.Buf, 1, N);
    Result := True;
  end;

  function ReadLine(out L: string): Boolean;
  var
    K: Integer;
  begin
    K := Pos(CRLF, IO.Buf);
    while K = 0 do
    begin
      if Length(IO.Buf) > MaxHeaderBytes then Exit(False);
      if not IO.ReadSome then Exit(False);
      K := Pos(CRLF, IO.Buf);
    end;
    L := Copy(IO.Buf, 1, K - 1);
    Delete(IO.Buf, 1, K + 1);
    Result := True;
  end;

  function ReadChunked(out Data: RawByteString): Integer; // 0 ok, 400, 413
  var
    SizeLine, Chunk, Dummy: string;
    Size: Int64;
    Part: RawByteString;
    K: Integer;
  begin
    Data := '';
    repeat
      if not ReadLine(SizeLine) then Exit(400);
      K := Pos(';', SizeLine);
      if K > 0 then SizeLine := Copy(SizeLine, 1, K - 1);
      Size := StrToInt64Def('$' + Trim(SizeLine), -1);
      if Size < 0 then Exit(400);
      if Length(Data) + Size > FMaxBody then Exit(413);
      if Size > 0 then
      begin
        if not ReadExact(Size, Part) then Exit(400);
        Data := Data + Part;
        if not ReadLine(Dummy) then Exit(400);
      end;
    until Size = 0;
    // trailers
    repeat
      if not ReadLine(Chunk) then Exit(400);
    until Chunk = '';
    Result := 0;
  end;

  procedure SendSimple(Code: Integer; const Msg: string);
  var
    J: TJSONObject;
    B: string;
  begin
    J := ErrorJSON(LowerCase(StringReplace(StatusText(Code), ' ', '_', [rfReplaceAll])), Msg);
    try
      B := J.AsJSON;
    finally
      J.Free;
    end;
    IO.WriteAll('HTTP/1.1 ' + IntToStr(Code) + ' ' + StatusText(Code) + CRLF +
      'Content-Type: application/json; charset=utf-8' + CRLF +
      'Content-Length: ' + IntToStr(Length(B)) + CRLF +
      'Connection: close' + CRLF + CRLF + B);
  end;

var
  Rc: Integer;
  ChunkBody: RawByteString;
begin
  IO := TConnIO.Create;
  IO.Sock := C.Sock;
  Verified := False;
  Subject := '';
  try
    SetSockTimeout(C.Sock, FTimeoutMs);
    if C.Kind = lkTLS then
    begin
      IO.SSL := SSL_new(FCtx);
      SSL_set_fd(IO.SSL, C.Sock);
      if SSL_accept(IO.SSL) <> 1 then
      begin
        LogDebug('handshake TLS recusado', ['peer', C.Peer, 'error', OpenSSLLastError]);
        Exit;
      end;
      Cert := SSL_get1_peer_certificate(IO.SSL);
      if Cert <> nil then
      begin
        Verified := SSL_get_verify_result(IO.SSL) = X509_V_OK;
        X509_NAME_oneline(X509_get_subject_name(Cert), @SubjBuf[0], SizeOf(SubjBuf));
        Subject := string(PAnsiChar(@SubjBuf[0]));
        X509_free(Cert);
      end;
    end;

    Served := 0;
    KeepAlive := True;
    while KeepAlive and not FStopping and (Served < MaxKeepAliveRequests) do
    begin
      HeadEnd := ReadUntilHeadEnd;
      if HeadEnd = 0 then Break;
      if HeadEnd < 0 then
      begin
        SendSimple(431, 'Cabeçalhos grandes demais.');
        Break;
      end;
      Head := Copy(IO.Buf, 1, HeadEnd - 1);
      Delete(IO.Buf, 1, HeadEnd + 3);
      Inc(Served);

      Req := THttpRequest.Create;
      Res := THttpResponse.Create;
      try
        Req.RemoteIP := C.Peer;
        Req.ClientIP := C.Peer;
        Req.IsTLS := C.Kind = lkTLS;
        Req.PeerVerified := Verified;
        Req.PeerSubject := Subject;
        Lines := Head.Split([CRLF]);
        if Length(Lines) = 0 then Break;
        Line := Lines[0];
        P := Pos(' ', Line);
        Req.Method := UpperCase(Copy(Line, 1, P - 1));
        Line := Copy(Line, P + 1, MaxInt);
        P := Pos(' ', Line);
        Req.RawTarget := Copy(Line, 1, P - 1);
        Req.Version := Trim(Copy(Line, P + 1, MaxInt));
        if (Req.Method = '') or (Req.RawTarget = '') or (Pos('HTTP/1.', Req.Version) <> 1) then
        begin
          SendSimple(400, 'Requisição inválida.');
          Break;
        end;
        P := Pos('?', Req.RawTarget);
        if P > 0 then
        begin
          Req.Path := UrlDecode(StringReplace(Copy(Req.RawTarget, 1, P - 1), '+', '%2B', [rfReplaceAll]));
          ParseQuery(Copy(Req.RawTarget, P + 1, MaxInt), Req.Query);
        end
        else
          Req.Path := UrlDecode(StringReplace(Req.RawTarget, '+', '%2B', [rfReplaceAll]));
        for I := 1 to High(Lines) do
        begin
          P := Pos(':', Lines[I]);
          if P = 0 then Continue;
          Name := LowerCase(Trim(Copy(Lines[I], 1, P - 1)));
          Value := Trim(Copy(Lines[I], P + 1, MaxInt));
          if Req.Headers.IndexOfName(Name) >= 0 then
            Req.Headers.Values[Name] := Req.Headers.Values[Name] + ', ' + Value
          else
            Req.Headers.Add(Name + ':' + Value);
        end;

        if Req.Version = 'HTTP/1.0' then
          KeepAlive := SameText(Req.Header('connection'), 'keep-alive')
        else
          KeepAlive := not SameText(Req.Header('connection'), 'close');

        TE := LowerCase(Req.Header('transfer-encoding'));
        CL := Req.Header('content-length');
        if Pos('chunked', TE) > 0 then
        begin
          Rc := ReadChunked(ChunkBody);
          if Rc <> 0 then
          begin
            if Rc = 413 then
              SendSimple(413, 'Corpo da requisição grande demais.')
            else
              SendSimple(400, 'Corpo chunked inválido.');
            Break;
          end;
          Req.Body := ChunkBody;
        end
        else if CL <> '' then
        begin
          BodyLen := StrToInt64Def(CL, -1);
          if BodyLen < 0 then
          begin
            SendSimple(400, 'Content-Length inválido.');
            Break;
          end;
          if BodyLen > FMaxBody then
          begin
            SendSimple(413, 'Corpo da requisição grande demais.');
            Break;
          end;
          if (BodyLen > 0) and not ReadExact(BodyLen, Req.Body) then Break;
        end;

        if SameText(Req.Header('expect'), '100-continue') then
          ; // o corpo já foi lido; clientes que esperam o 100 seguem após o timeout curto deles

        HeadOnly := Req.Method = 'HEAD';
        try
          FDispatch(Req, Res);
        except
          on E: Exception do
          begin
            LogError('erro não tratado', ['path', Req.Path, 'error', E.Message]);
            Res.SendError(500, 'internal_error', 'Erro interno.');
          end;
        end;

        Out_ := 'HTTP/1.1 ' + IntToStr(Res.Status) + ' ' + StatusText(Res.Status) + CRLF;
        if (Res.Status <> 204) and (Res.ContentType <> '') then
          Out_ := Out_ + 'Content-Type: ' + Res.ContentType + CRLF;
        if Res.Status <> 204 then
          Out_ := Out_ + 'Content-Length: ' + IntToStr(Length(Res.Body)) + CRLF;
        for I := 0 to Res.Headers.Count - 1 do
          Out_ := Out_ + Res.Headers.Names[I] + ': ' + Trim(Res.Headers.ValueFromIndex[I]) + CRLF;
        if Req.RequestId <> '' then
          Out_ := Out_ + 'x-request-id: ' + Req.RequestId + CRLF;
        Out_ := Out_ + 'Server: dfe' + CRLF;
        if KeepAlive then
          Out_ := Out_ + 'Connection: keep-alive' + CRLF
        else
          Out_ := Out_ + 'Connection: close' + CRLF;
        Out_ := Out_ + CRLF;
        if not HeadOnly and (Res.Status <> 204) then
          Out_ := Out_ + Res.Body;
        if not IO.WriteAll(Out_) then Break;
      finally
        Req.Free;
        Res.Free;
      end;
    end;
  finally
    if IO.SSL <> nil then
    begin
      SSL_shutdown(IO.SSL);
      SSL_free(IO.SSL);
      ERR_clear_error;
    end;
    fpShutdown(C.Sock, SHUT_RDWR);
    CloseSocket(C.Sock);
    IO.Free;
  end;
end;

end.
