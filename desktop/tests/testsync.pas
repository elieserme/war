{ The sync against a fake API (docs/12 §3, §5.2, §5.3, §8): the first load page by page, the changes
  from the cursor, the deletes, the 410 that loads everything again, the queue in order with its
  retries and conflicts, and the threads (the events wake the sync; stopping cuts the stream). }
unit testSync;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry, uApi, uDb, uSyncEngine, testFakeApi;

type
  TSyncTest = class(TTestCase)
  private
    FDir: string;
    FFake: TFakeApi;
    FTokens: TTokens;
    FApi: TApiClient;
    FDb: TLocalDb;
    FEngine: TSyncEngine;
    function Count(const Sql: string): Integer;
    function Value(const Sql: string): string;
    procedure Feed;
    procedure Sale(const Id: string; Refuse: Boolean = False);
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure TheFirstPullLoadsEverythingPageByPage;
    procedure TheNextPullBringsOnlyWhatChanged;
    procedure ADeleteRemovesTheRow;
    procedure AnotherScopeLoadsEverythingAgain;
    procedure AnEntityItDoesNotKnowIsSkipped;
    procedure TheQueueGoesUpInOrder;
    procedure AFailureOfTheServerHoldsTheQueue;
    procedure ARefusalBecomesAConflict;
    procedure AConflictCanBeRetriedOrDiscarded;
    procedure WithoutNetworkItIsOffline;
    procedure TheEventsWakeTheSync;
    procedure StoppingCutsTheStream;
    procedure TheStatusBarSaysWhatIsGoingOn;
  end;

  { Against a real API, only when DESKTOP_LIVE_API (the base, .../v1), DESKTOP_LIVE_EMAIL and
    DESKTOP_LIVE_PASSWORD are set: the first load, then a brand made there arrives here by the
    stream of the events, and its delete too. It changes the data of that company (one brand, made
    and deleted), so point it only at a development API. }
  TLiveSyncTest = class(TTestCase)
  published
    procedure TheRealApiSyncsThroughTheEvents;
  end;

implementation

uses
  fpjson, sqldb, DateUtils, testCore, uSyncService, fMain;

procedure TSyncTest.SetUp;
var
  Auth: TJSONData;
  Body: TJSONObject;
begin
  FDir := TempDir;
  FFake := TFakeApi.Create;
  FTokens := TTokens.Create;
  FApi := TApiClient.Create(FFake.Url, FTokens);
  Body := TJSONObject.Create(['email', 'dono@loja.test', 'password', 'senha123']);
  try
    Auth := FApi.Post('/auth/signin', Body, False);
    try
      FTokens.SetTokens(TJSONObject(Auth).Get('accessToken', ''), TJSONObject(Auth).Get('refreshToken', ''));
    finally
      Auth.Free;
    end;
  finally
    Body.Free;
  end;
  FDb := TLocalDb.Create(FDir + 'sync.db');
  FEngine := TSyncEngine.Create(FDb, FApi);
end;

procedure TSyncTest.TearDown;
begin
  FEngine.Free;
  FDb.Free;
  FApi.Free;
  FTokens.Free;
  FFake.Hang := False;
  FFake.Free;
  RemoveDir(FDir);
end;

function TSyncTest.Count(const Sql: string): Integer;
begin
  Result := StrToInt(Value(Sql));
end;

function TSyncTest.Value(const Sql: string): string;
var
  Q: TSQLQuery;
begin
  Q := FDb.Query(Sql);
  try
    Q.Open;
    Result := Q.Fields[0].AsString;
    Q.Close;
  finally
    Q.Free;
  end;
  FDb.Commit;
end;

procedure TSyncTest.Feed;
begin
  FFake.AddChange('store', 's1', '{"id":"s1","name":"Loja Centro"}');
  FFake.AddChange('warehouse', 'w1', '{"id":"w1","storeId":"s1","code":"01","name":"Depósito","isDefault":true,"active":true}');
  FFake.AddChange('product', 'p1', '{"id":"p1","kind":"product","sku":"CAFE-1","barcode":"789100","name":"Café 500 g",' +
    '"salePrice":"18.90","active":true}');
  FFake.AddChange('product', 'p2', '{"id":"p2","kind":"product","sku":"ACUC-1","barcode":null,"name":"Açúcar 1 kg",' +
    '"salePrice":"5.49","active":false}');
  FFake.AddChange('stock_balance', 'b1', '{"id":"b1","productId":"p1","warehouseId":"w1","storeId":"s1",' +
    '"quantity":"12.000","available":"10.000"}');
end;

procedure TSyncTest.Sale(const Id: string; Refuse: Boolean);
var
  Body: TJSONObject;
begin
  Body := TJSONObject.Create(['id', Id, 'code', 'OFF-' + Id, 'storeId', 's1', 'issueDate', FormatDateTime('yyyy-mm-dd', Now),
    'total', '18.90', 'refuse', Refuse]);
  try
    // As the PDV saves it: the local record first, then its place in the queue
    FDb.Execute('INSERT INTO sales_order (id, code, store_id, issue_date, total, json) VALUES (:id, :code, ''s1'', :day, ''18.90'', :json)',
      ['id', Id, 'code', 'OFF-' + Id, 'day', FormatDateTime('yyyy-mm-dd', Now), 'json', Body.AsJSON]);
    FEngine.Enqueue('sales_order', Id, Body);
  finally
    Body.Free;
  end;
end;

procedure TSyncTest.TheFirstPullLoadsEverythingPageByPage;
begin
  Feed;
  FEngine.PageSize := 2;
  AssertEquals('applied', 5, FEngine.Pull);
  AssertEquals('pages', 3, FFake.ChangesServed);
  AssertEquals(2, Count('SELECT count(*) FROM product'));
  AssertEquals('Café 500 g', Value('SELECT name FROM product WHERE barcode = ''789100'''));
  AssertEquals('the money is text', '18.90', Value('SELECT sale_price FROM product WHERE id = ''p1'''));
  AssertEquals('a boolean', 0, Count('SELECT active FROM product WHERE id = ''p2'''));
  AssertEquals('a null', 1, Count('SELECT count(*) FROM product WHERE id = ''p2'' AND barcode IS NULL'));
  AssertEquals('10.000', Value('SELECT available FROM stock_balance WHERE product_id = ''p1'''));
  AssertTrue('the whole record', Pos('"sku" : "CAFE-1"', Value('SELECT json FROM product WHERE id = ''p1''')) > 0);
  AssertEquals('s1:5', Value('SELECT cursor FROM sync_state'));
  AssertTrue('synced at', FEngine.SyncedAt <> '');
end;

procedure TSyncTest.TheNextPullBringsOnlyWhatChanged;
begin
  Feed;
  FEngine.Pull;
  AssertEquals('nothing new', 0, FEngine.Pull);
  FFake.AddChange('product', 'p1', '{"id":"p1","sku":"CAFE-1","name":"Café 1 kg","salePrice":"34.90","active":true}');
  AssertEquals('only the change', 1, FEngine.Pull);
  AssertEquals('Café 1 kg', Value('SELECT name FROM product WHERE id = ''p1'''));
  AssertEquals('34.90', Value('SELECT sale_price FROM product WHERE id = ''p1'''));
  AssertEquals(2, Count('SELECT count(*) FROM product'));
end;

procedure TSyncTest.ADeleteRemovesTheRow;
begin
  Feed;
  FEngine.Pull;
  FFake.AddDelete('product', 'p2');
  FEngine.Pull;
  AssertEquals(1, Count('SELECT count(*) FROM product'));
  AssertEquals(0, Count('SELECT count(*) FROM product WHERE id = ''p2'''));
end;

procedure TSyncTest.AnotherScopeLoadsEverythingAgain;
begin
  Feed;
  FEngine.Pull;
  // A row the API no longer sends (another store): it must not survive the reset
  FDb.Execute('INSERT INTO product (id, name, json) VALUES (''p9'', ''De outra loja'', ''{}'')', []);
  FFake.Scope := 's2';
  AssertEquals('all again', 5, FEngine.Pull);
  AssertEquals(0, Count('SELECT count(*) FROM product WHERE id = ''p9'''));
  AssertEquals(2, Count('SELECT count(*) FROM product'));
  AssertEquals('s2:5', Value('SELECT cursor FROM sync_state'));
end;

procedure TSyncTest.AnEntityItDoesNotKnowIsSkipped;
begin
  FFake.AddChange('fiscal_note', 'n1', '{"id":"n1"}');
  FFake.AddChange('brand', 'm1', '{"id":"m1","name":"Nexa"}');
  AssertEquals('only the brand', 1, FEngine.Pull);
  AssertEquals('Nexa', Value('SELECT name FROM brand'));
end;

procedure TSyncTest.TheQueueGoesUpInOrder;
var
  Body: TJSONObject;
begin
  Body := TJSONObject.Create(['id', 'c1', 'name', 'Cliente novo', 'document', '12345678909']);
  try
    FEngine.Enqueue('partner', 'c1', Body);
  finally
    Body.Free;
  end;
  Sale('o1');
  Sale('o2');
  AssertEquals(3, FEngine.Pending);
  AssertEquals('sent', 3, FEngine.Push);
  AssertEquals(3, FFake.Posts.Count);
  AssertEquals('the customer first', 'partners', FFake.Posts.Names[0]);
  AssertTrue(Pos('"o1"', FFake.Posts[1]) > 0);
  AssertTrue(Pos('"o2"', FFake.Posts[2]) > 0);
  AssertEquals(0, FEngine.Pending);
  // The answer of the API replaced the provisional code
  AssertEquals('V-2', Value('SELECT code FROM sales_order WHERE id = ''o1'''));
  AssertEquals(3, Count('SELECT count(*) FROM outbox WHERE status = ''sent'' AND sent_at IS NOT NULL'));
  AssertEquals('nothing twice', 0, FEngine.Push);
end;

procedure TSyncTest.AFailureOfTheServerHoldsTheQueue;
begin
  Sale('o1');
  Sale('o2');
  FFake.FailNext(503);
  AssertEquals('none sent', 0, FEngine.Push);
  AssertEquals('the one after it waits', 0, FFake.Posts.Count);
  AssertEquals(2, FEngine.Pending);
  AssertEquals(1, Count('SELECT attempts FROM outbox WHERE entity_id = ''o1'''));
  AssertTrue('a next attempt', Value('SELECT next_try_at FROM outbox WHERE entity_id = ''o1''') > UtcStamp);
  // Before its time, nothing goes
  AssertEquals(0, FEngine.Push);
  FDb.Execute('UPDATE outbox SET next_try_at = :at', ['at', UtcStamp(-1)]);
  AssertEquals('both now', 2, FEngine.Push);
  AssertTrue(Pos('"o1"', FFake.Posts[0]) > 0);
end;

procedure TSyncTest.ARefusalBecomesAConflict;
var
  Items: TOutboxItems;
begin
  Sale('o1');
  Sale('o2');
  FFake.FailNext(422);
  AssertEquals('the next one still goes', 1, FEngine.Push);
  AssertEquals(1, FEngine.Conflicts);
  AssertEquals(0, FEngine.Pending);
  Items := FEngine.Items;
  AssertEquals('the conflict first', 'conflict', Items[0].Status);
  AssertEquals('o1', Items[0].EntityId);
  AssertTrue(Items[0].Error, Pos('Recusado 422.', Items[0].Error) > 0);
  AssertTrue('the field', Pos('Sem estoque.', Items[0].Error) > 0);
  AssertEquals('the conflict is not sent again', 0, FEngine.Push);
end;

procedure TSyncTest.AConflictCanBeRetriedOrDiscarded;
var
  Items: TOutboxItems;
begin
  Sale('o1');
  Sale('o2');
  FFake.FailNext(409);
  FFake.FailNext(409);
  FEngine.Push;
  AssertEquals(2, FEngine.Conflicts);
  Items := FEngine.Items;
  FEngine.Retry(Items[0].Id);
  AssertEquals(1, FEngine.Pending);
  AssertEquals(1, FEngine.Push);
  // The other one is given up: it leaves the queue and the sales
  Items := FEngine.Items;
  AssertEquals('conflict', Items[0].Status);
  FEngine.Discard(Items[0].Id);
  AssertEquals(0, FEngine.Conflicts);
  AssertEquals(1, Count('SELECT count(*) FROM sales_order'));
  AssertEquals(1, Count('SELECT count(*) FROM outbox'));
end;

procedure TSyncTest.WithoutNetworkItIsOffline;
begin
  Sale('o1');
  FApi.BaseUrl := 'http://127.0.0.1:1/v1';
  try
    FEngine.Push;
    Fail('it pushed without network');
  except
    on ENetworkError do
      ;
  end;
  AssertEquals('kept for later', 1, FEngine.Pending);
  AssertEquals('no attempt counted', 0, Count('SELECT attempts FROM outbox'));
end;

type
  TCheck = function: Boolean of object;

function WaitUntil(Check: TCheck; Ms: Integer): Boolean;
var
  Deadline: TDateTime;
begin
  Deadline := IncMilliSecond(Now, Ms);
  repeat
    if Check() then
      Exit(True);
    Sleep(20);
  until Now > Deadline;
  Result := Check();
end;

type
  TProbe = class
    Service: TSyncService;
    Fake: TFakeApi;
    function Woken: Boolean;
    function Listening: Boolean;
  end;

function TProbe.Woken: Boolean;
begin
  // The first round, the opening of the stream, the event and the pulls after each one settled
  Result := (Service.Events.Changes >= 1) and (Service.Sync.Cycles >= 4);
end;

function TProbe.Listening: Boolean;
begin
  Result := Fake.EventsServed >= 1;
end;

procedure TSyncTest.TheEventsWakeTheSync;
var
  Probe: TProbe;
begin
  Feed;
  FFake.Events := 'retry: 5000' + #10 + ': ok' + #10#10 + 'event: change' + #10 +
    'data: {"entities":["product"]}' + #10#10 + ': ping' + #10#10;
  Probe := TProbe.Create;
  try
    Probe.Fake := FFake;
    Probe.Service := TSyncService.Create(FDir + 'sync.db', FApi, nil);
    try
      // The timer is far: only the opening of the stream and the event wake it
      Probe.Service.Sync.Interval := 60000;
      Probe.Service.Sync.Settle := 300;
      Probe.Service.Sync.Wake;
      AssertTrue('woken by the stream', WaitUntil(@Probe.Woken, 5000));
      AssertEquals('pulled in the thread', 2, Count('SELECT count(*) FROM product'));
      AssertTrue('online', Probe.Service.Sync.Status.Online);
    finally
      Probe.Service.Free;
    end;
  finally
    Probe.Free;
  end;
end;

procedure TSyncTest.StoppingCutsTheStream;
var
  Probe: TProbe;
  Started: TDateTime;
begin
  FFake.Hang := True;
  Probe := TProbe.Create;
  try
    Probe.Fake := FFake;
    Probe.Service := TSyncService.Create(FDir + 'sync.db', FApi, nil);
    try
      AssertTrue('the stream opened', WaitUntil(@Probe.Listening, 5000));
      Started := Now;
      Probe.Service.Events.Stop;
      AssertTrue('stopped at once: ' + IntToStr(MilliSecondsBetween(Now, Started)) + ' ms', MilliSecondsBetween(Now, Started) < 1500);
    finally
      FFake.Hang := False;
      Probe.Service.Free;
    end;
  finally
    Probe.Free;
  end;
end;

procedure TSyncTest.TheStatusBarSaysWhatIsGoingOn;
var
  S: TSyncStatus;
begin
  S := Default(TSyncStatus);
  AssertEquals('Offline: usando os dados guardados neste computador', StatusText(S));
  S.Pending := 2;
  AssertEquals('Offline: usando os dados guardados neste computador (2 itens esperam a conexão)', StatusText(S));
  S.Online := True;
  AssertEquals('Enviando 2 itens da fila', StatusText(S));
  S.Conflicts := 1;
  AssertEquals('the conflict comes first', '1 item recusado na fila de envio: veja o motivo', StatusText(S));
  S.Conflicts := 0;
  S.Pending := 0;
  AssertEquals('Sincronizando...', StatusText(S));
  S.SyncedAt := '2026-11-24T13:05:00Z';
  AssertEquals('Sincronizado às ' + FormatDateTime('hh:nn', UniversalTimeToLocal(EncodeDateTime(2026, 11, 24, 13, 5, 0, 0))),
    StatusText(S));
end;

type
  TLiveProbe = class
    Db: TLocalDb;
    Id: string;
    function Has: Boolean;
    function Gone: Boolean;
  end;

function TLiveProbe.Has: Boolean;
var
  Q: TSQLQuery;
begin
  Q := Db.Query('SELECT count(*) FROM brand WHERE id = :id');
  try
    Q.ParamByName('id').AsString := Id;
    Q.Open;
    Result := Q.Fields[0].AsInteger = 1;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function TLiveProbe.Gone: Boolean;
begin
  Result := not Has;
end;

procedure TLiveSyncTest.TheRealApiSyncsThroughTheEvents;
var
  Dir: string;
  Tokens: TTokens;
  Api: TApiClient;
  Db: TLocalDb;
  Engine: TSyncEngine;
  Service: TSyncService;
  Probe: TLiveProbe;
  Body: TJSONObject;
  Answer: TJSONData;
  Started: TDateTime;
  Loaded: Integer;
begin
  Dir := TempDir;
  Tokens := TTokens.Create;
  Api := TApiClient.Create(GetEnvironmentVariable('DESKTOP_LIVE_API'), Tokens);
  Probe := TLiveProbe.Create;
  Db := nil;
  try
    Body := TJSONObject.Create(['email', GetEnvironmentVariable('DESKTOP_LIVE_EMAIL'),
      'password', GetEnvironmentVariable('DESKTOP_LIVE_PASSWORD')]);
    try
      Answer := Api.Post('/auth/signin', Body, False);
      try
        Tokens.SetTokens(TJSONObject(Answer).Get('accessToken', ''), TJSONObject(Answer).Get('refreshToken', ''));
      finally
        Answer.Free;
      end;
    finally
      Body.Free;
    end;
    Db := TLocalDb.Create(Dir + 'live.db');
    Probe.Db := Db;
    Engine := TSyncEngine.Create(Db, Api);
    try
      Started := Now;
      Loaded := Engine.Pull;
      WriteLn(StdErr, Format('  live: %d records in %d ms', [Loaded, MilliSecondsBetween(Now, Started)]));
      AssertTrue('the first load', Loaded > 0);
    finally
      Engine.Free;
    end;
    Service := TSyncService.Create(Dir + 'live.db', Api, nil);
    try
      Service.Sync.Interval := 600000;
      Sleep(1500);
      Body := TJSONObject.Create(['name', 'Marca do teste do desktop ' + IntToStr(Random(100000))]);
      try
        Answer := Api.Post('/brands', Body);
        try
          Probe.Id := TJSONObject(Answer).Get('id', '');
        finally
          Answer.Free;
        end;
      finally
        Body.Free;
      end;
      Started := Now;
      AssertTrue('the brand came by the events (' + IntToStr(Service.Sync.Cycles) + ' syncs, ' +
        Service.Sync.Status.Error + ')', WaitUntil(@Probe.Has, 12000));
      WriteLn(StdErr, Format('  live: the brand arrived in %d ms', [MilliSecondsBetween(Now, Started)]));
      Api.Call('DELETE', '/brands/' + Probe.Id).Free;
      AssertTrue('the delete came too', WaitUntil(@Probe.Gone, 12000));
      AssertTrue('events', Service.Events.Changes >= 2);
    finally
      Service.Free;
    end;
  finally
    Probe.Free;
    Db.Free;
    Api.Free;
    Tokens.Free;
    RemoveDir(Dir);
  end;
end;

initialization
  RegisterTest(TSyncTest);
  if GetEnvironmentVariable('DESKTOP_LIVE_API') <> '' then
    RegisterTest(TLiveSyncTest);

end.
