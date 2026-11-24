{ The sync in the background (docs/12 §5.2):
  - TSyncThread sends the outbox and pulls the changes (TSyncEngine) on its own connection to the
    local database; it wakes on an event of the API, when a screen saves something (Wake) and every
    30 s. It tells the main thread how it went (TSyncStatus) through TThread.Queue.
  - TEventsThread keeps GET /v1/sync/events open and wakes the sync on each change (and when the
    stream opens again, for what changed meanwhile), and once more a little later: the API answers
    a row only once it is 5 s old (Settle, so a transaction still committing is not skipped), and
    the event comes before that. Dropped, it connects again after 1 s, then
    longer up to 60 s; a 401 renews the token first.
  - TSyncService owns both, for the session of one company; Stop ends them at once (the stream is
    cut, not waited for). Without network both keep trying, and the app works offline meanwhile. }
unit uSyncService;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, SyncObjs, uApi, uTls, uSyncEngine;

type
  TSyncStatus = record
    { The last attempt reached the API. }
    Online: Boolean;
    Pending, Conflicts: Integer;
    { The last pull that reached the API (UTC, ISO), or ''. }
    SyncedAt: string;
    { A failure that is not the network (shown in the status bar). }
    Error: string;
    { The refresh was refused: sign in again. }
    SessionEnded: Boolean;
  end;

  TSyncStatusEvent = procedure(const Status: TSyncStatus) of object;

  TSyncThread = class(TThread)
  private
    FDbFile: string;
    FApi: TApiClient;
    FWake: TEventObject;
    FLock: TCriticalSection;
    FStatus: TSyncStatus;
    FOnStatus: TSyncStatusEvent;
    FInterval: Cardinal;
    FSettle: Cardinal;
    FFollowUp: QWord; // the tick of the pull after an event, or 0
    FCycles: Integer;
    procedure Cycle(Engine: TSyncEngine);
    procedure Deliver;
  protected
    procedure Execute; override;
  public
    constructor Create(const ADbFile: string; AApi: TApiClient; AOnStatus: TSyncStatusEvent);
    destructor Destroy; override;
    procedure Wake;
    { The API said something changed: a pull now and another once the rows settled there. }
    procedure Changed;
    procedure Stop;
    function Status: TSyncStatus;
    { How many times it synced (the tests). }
    property Cycles: Integer read FCycles;
    property Interval: Cardinal read FInterval write FInterval;
    { How long after an event the second pull comes (the Settle of the API, 5 s, plus a margin; the event comes up to 1 s after the write). }
    property Settle: Cardinal read FSettle write FSettle;
  end;

  TEventsThread = class(TThread)
  private
    FApi: TApiClient;
    FSync: TSyncThread;
    FStop: TEventObject;
    FLock: TCriticalSection;
    FClient: TCuttableHttpClient;
    FOpened: Boolean;
    FChanges: Integer;
    FEvent, FPending: string;
    function Listen: Boolean;
    procedure Line(const Text: string);
  protected
    procedure Execute; override;
  public
    constructor Create(AApi: TApiClient; ASync: TSyncThread);
    destructor Destroy; override;
    procedure Stop;
    { How many change events came (the tests). }
    property Changes: Integer read FChanges;
  end;

  TSyncService = class
  private
    FSync: TSyncThread;
    FEvents: TEventsThread;
  public
    constructor Create(const DbFile: string; Api: TApiClient; OnStatus: TSyncStatusEvent);
    destructor Destroy; override;
    { Something was saved here: send it now. }
    procedure Wake;
    property Sync: TSyncThread read FSync;
    property Events: TEventsThread read FEvents;
  end;

implementation

uses
  uDb;

const
  ReconnectFirst = 1000;
  ReconnectMost = 60000;

type
  { The body of the stream, line by line as it arrives. }
  TLineSink = class(TStream)
  private
    FOwner: TEventsThread;
    FBuffer: string;
  public
    constructor Create(AOwner: TEventsThread);
    function Write(const Buffer; Count: Longint): Longint; override;
    function Read(var Buffer; Count: Longint): Longint; override;
    function Seek(const Offset: Int64; Origin: TSeekOrigin): Int64; override;
  end;

{ TSyncThread }

constructor TSyncThread.Create(const ADbFile: string; AApi: TApiClient; AOnStatus: TSyncStatusEvent);
begin
  FDbFile := ADbFile;
  FApi := AApi;
  FOnStatus := AOnStatus;
  FWake := TEventObject.Create(nil, True, False, '');
  FLock := TCriticalSection.Create;
  FInterval := 30000;
  FSettle := 5500;
  FreeOnTerminate := False;
  inherited Create(False);
end;

destructor TSyncThread.Destroy;
begin
  Stop;
  RemoveQueuedEvents(Self);
  FWake.Free;
  FLock.Free;
  inherited Destroy;
end;

procedure TSyncThread.Wake;
begin
  FWake.SetEvent;
end;

procedure TSyncThread.Changed;
begin
  FLock.Enter;
  try
    FFollowUp := GetTickCount64 + FSettle;
  finally
    FLock.Leave;
  end;
  FWake.SetEvent;
end;

procedure TSyncThread.Stop;
begin
  if not Finished then
  begin
    Terminate;
    FWake.SetEvent;
    WaitFor;
  end;
end;

function TSyncThread.Status: TSyncStatus;
begin
  FLock.Enter;
  try
    Result := FStatus;
  finally
    FLock.Leave;
  end;
end;

procedure TSyncThread.Cycle(Engine: TSyncEngine);
var
  S: TSyncStatus;
begin
  S := Default(TSyncStatus);
  S.Online := True;
  try
    Engine.Push;
    Engine.Pull;
  except
    on ENetworkError do
      S.Online := False;
    on E: EApiError do
      if E.Status = 401 then
        S.SessionEnded := True
      else
        S.Error := E.Message;
    on E: Exception do
      S.Error := E.Message;
  end;
  try
    S.Pending := Engine.Pending;
    S.Conflicts := Engine.Conflicts;
    S.SyncedAt := Engine.SyncedAt;
  except
    on E: Exception do
      S.Error := E.Message;
  end;
  FLock.Enter;
  try
    FStatus := S;
  finally
    FLock.Leave;
  end;
  InterLockedIncrement(FCycles);
  Queue(@Deliver);
end;

procedure TSyncThread.Deliver;
begin
  if Assigned(FOnStatus) then
    FOnStatus(Status);
end;

procedure TSyncThread.Execute;
var
  Db: TLocalDb;
  Engine: TSyncEngine;
  Started, Wait: QWord;
begin
  Db := nil;
  Engine := nil;
  try
    try
      Db := TLocalDb.Create(FDbFile);
      Engine := TSyncEngine.Create(Db, FApi);
      while not Terminated do
      begin
        // A wake while it syncs leaves the event set: one more round at once
        FWake.ResetEvent;
        Started := GetTickCount64;
        Cycle(Engine);
        if Terminated then
          Break;
        FLock.Enter;
        try
          // A pull that began after the follow-up was due covered it
          if (FFollowUp <> 0) and (FFollowUp <= Started) then
            FFollowUp := 0;
          Wait := FInterval;
          if FFollowUp <> 0 then
            if FFollowUp <= GetTickCount64 then
              Wait := 0
            else if FFollowUp - GetTickCount64 < Wait then
              Wait := FFollowUp - GetTickCount64;
        finally
          FLock.Leave;
        end;
        FWake.WaitFor(Wait);
      end;
    except
      on E: Exception do
      begin
        FLock.Enter;
        try
          FStatus.Error := E.Message;
        finally
          FLock.Leave;
        end;
        Queue(@Deliver);
      end;
    end;
  finally
    Engine.Free;
    Db.Free;
  end;
end;

{ TLineSink }

constructor TLineSink.Create(AOwner: TEventsThread);
begin
  inherited Create;
  FOwner := AOwner;
end;

function TLineSink.Write(const Buffer; Count: Longint): Longint;
var
  Chunk: string;
  I: Integer;
begin
  SetLength(Chunk, Count);
  if Count > 0 then
    Move(Buffer, Chunk[1], Count);
  FBuffer := FBuffer + Chunk;
  I := Pos(#10, FBuffer);
  while I > 0 do
  begin
    FOwner.Line(TrimRight(Copy(FBuffer, 1, I - 1)));
    Delete(FBuffer, 1, I);
    I := Pos(#10, FBuffer);
  end;
  Result := Count;
end;

function TLineSink.Read(var Buffer; Count: Longint): Longint;
begin
  Result := 0;
end;

function TLineSink.Seek(const Offset: Int64; Origin: TSeekOrigin): Int64;
begin
  Result := 0;
end;

{ TEventsThread }

constructor TEventsThread.Create(AApi: TApiClient; ASync: TSyncThread);
begin
  FApi := AApi;
  FSync := ASync;
  FStop := TEventObject.Create(nil, True, False, '');
  FLock := TCriticalSection.Create;
  FreeOnTerminate := False;
  inherited Create(False);
end;

destructor TEventsThread.Destroy;
begin
  Stop;
  FStop.Free;
  FLock.Free;
  inherited Destroy;
end;

procedure TEventsThread.Stop;
begin
  if Finished then
    Exit;
  Terminate;
  FStop.SetEvent;
  FLock.Enter;
  try
    if FClient <> nil then
      FClient.Cut;
  finally
    FLock.Leave;
  end;
  WaitFor;
end;

procedure TEventsThread.Line(const Text: string);
begin
  // The comment that opens the stream: what changed while it was closed is pulled now
  if Text = ': ok' then
  begin
    FOpened := True;
    FSync.Changed;
  end
  else if Copy(Text, 1, 7) = 'event: ' then
    FEvent := Copy(Text, 8, MaxInt)
  else if Copy(Text, 1, 6) = 'data: ' then
    FPending := Copy(Text, 7, MaxInt)
  else if Text = '' then
  begin
    if (FEvent = 'change') and (FPending <> '') then
    begin
      InterLockedIncrement(FChanges);
      FSync.Changed;
    end;
    FEvent := '';
    FPending := '';
  end;
end;

function TEventsThread.Listen: Boolean;
var
  Token: string;
  Client: TCuttableHttpClient;
  Sink: TLineSink;
  Status: Integer;
begin
  Result := False;
  FOpened := False;
  Token := FApi.Tokens.Access;
  if (Token = '') and FApi.RefreshAfter('') then
    Token := FApi.Tokens.Access;
  if Token = '' then
    Exit;
  Client := TCuttableHttpClient(NewHttpClient(TCuttableHttpClient));
  Sink := TLineSink.Create(Self);
  try
    Client.AddHeader('Accept', 'text/event-stream');
    Client.AddHeader('User-Agent', 'decisao-desktop/1');
    Client.AddHeader('Authorization', 'Bearer ' + Token);
    // A ping comes every 25 s: a minute in silence is a dead connection
    Client.IOTimeout := 60000;
    FLock.Enter;
    try
      if Terminated then
        Exit;
      FClient := Client;
    finally
      FLock.Leave;
    end;
    try
      Client.HTTPMethod('GET', FApi.BaseUrl + '/sync/events', Sink, [200]);
    except
      // Dropped, refused or cut: the loop decides when to try again
    end;
    Status := Client.ResponseStatusCode;
    FLock.Enter;
    try
      FClient := nil;
    finally
      FLock.Leave;
    end;
    // The token expired (the API closes the stream then, or refuses it): a new one, at once
    if (Status = 401) and FApi.RefreshAfter(Token) then
      Exit(True);
    Result := FOpened;
  finally
    Sink.Free;
    Client.Free;
  end;
end;

procedure TEventsThread.Execute;
var
  Delay: Cardinal;
begin
  Delay := ReconnectFirst;
  while not Terminated do
  begin
    try
      if Listen then
        Delay := ReconnectFirst
      else if Delay < ReconnectMost then
        Delay := Delay * 2;
    except
      // Never ends the thread: the next attempt comes
    end;
    if Terminated then
      Break;
    if Delay > ReconnectMost then
      Delay := ReconnectMost;
    FStop.WaitFor(Delay);
  end;
end;

{ TSyncService }

constructor TSyncService.Create(const DbFile: string; Api: TApiClient; OnStatus: TSyncStatusEvent);
begin
  FSync := TSyncThread.Create(DbFile, Api, OnStatus);
  FEvents := TEventsThread.Create(Api, FSync);
end;

destructor TSyncService.Destroy;
begin
  // The stream first: it wakes the sync
  FEvents.Free;
  FSync.Free;
  inherited Destroy;
end;

procedure TSyncService.Wake;
begin
  FSync.Wake;
end;

end.
