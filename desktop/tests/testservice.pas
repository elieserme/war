{ The service orders and the stock of the products (docs/12 §4.3, §5.1): what an order needs, the
  order saved with a new customer that goes first in the queue, the list and its search, the
  detail, the intake receipt, the balances by warehouse and the queue sending both in order. }
unit testService;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry, uDb, uServiceOrder;

type
  TServiceOrderTest = class(TTestCase)
  private
    FDir: string;
    FDb: TLocalDb;
    function Value(const Sql: string): string;
    function Draft: TServiceOrderDraft;
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure AnOrderNeedsCustomerIssueAndEquipment;
    procedure AnOrderWithANewCustomerQueuesTheCustomerFirst;
    procedure AnOrderOfAKnownCustomer;
    procedure TheListFindsByCodeCustomerAndSerial;
    procedure TheDetailAndTheIntakeReceipt;
    procedure TheStockByWarehouse;
    procedure TheQueueSendsTheCustomerThenTheOrder;
  end;

implementation

uses
  fpjson, jsonparser, sqldb, DateUtils, testCore, testFakeApi, uApi, uMirror, uSyncEngine, uReceipt;

procedure TServiceOrderTest.SetUp;
var
  Writer: TMirrorWriter;

  procedure Put(const Entity, Json: string);
  var
    Data: TJSONObject;
  begin
    Data := TJSONObject(GetJSON(Json));
    try
      Writer.Upsert(Entity, Data);
    finally
      Data.Free;
    end;
  end;

begin
  FDir := TempDir;
  FDb := TLocalDb.Create(FDir + 'os.db');
  Writer := TMirrorWriter.Create(FDb);
  try
    Put('warehouse', '{"id":"w1","storeId":"s1","code":"01","name":"Loja","isDefault":true,"active":true}');
    Put('warehouse', '{"id":"w2","storeId":"s1","code":"02","name":"Assistência","isDefault":false,"active":true}');
    Put('product', '{"id":"p1","kind":"product","sku":"TELA-A10","name":"Tela Galaxy A10","salePrice":"120.00","active":true}');
    Put('stock_balance', '{"id":"b1","productId":"p1","warehouseId":"w1","quantity":"3.0000","reserved":"1.0000","available":"2.0000"}');
    Put('stock_balance', '{"id":"b2","productId":"p1","warehouseId":"w2","quantity":"5.0000","reserved":"0.0000","available":"5.0000"}');
    Put('partner', '{"id":"c1","name":"Maria Souza","document":"12345678909","active":true}');
    Put('service_order', '{"id":"o1","code":"OS-000041","status":"in_progress","storeId":"s1","customerId":"c1",' +
      '"openedAt":"2026-11-20T13:00:00Z","priority":"high","reportedIssue":"Tela quebrada","diagnosis":"Trocar a tela",' +
      '"equipments":[{"equipmentType":"Celular","brand":"Samsung","model":"A10","serialNumber":"R58M123","imei":"351234567890123"}],' +
      '"items":[{"description":"Tela Galaxy A10","quantity":"1.0000","unitPrice":"120.00","total":"120.00"}],"total":"120.00"}');
    Put('service_order', '{"id":"o2","code":"OS-000040","status":"delivered","storeId":"s1","customerId":"c1",' +
      '"openedAt":"2026-11-18T13:00:00Z","priority":"normal","reportedIssue":"Não carrega",' +
      '"equipments":[{"equipmentType":"Notebook","brand":"Dell"}]}');
    Put('service_order', '{"id":"o3","code":"OS-000039","status":"open","storeId":"s2","customerId":"c1",' +
      '"openedAt":"2026-11-19T13:00:00Z","reportedIssue":"Outra loja","equipments":[]}');
    FDb.Commit;
  finally
    Writer.Free;
  end;
end;

procedure TServiceOrderTest.TearDown;
begin
  FDb.Free;
  RemoveDir(FDir);
end;

function TServiceOrderTest.Value(const Sql: string): string;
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

function TServiceOrderTest.Draft: TServiceOrderDraft;
begin
  Result := Default(TServiceOrderDraft);
  Result.NewCustomer.Name := 'João Pereira';
  Result.NewCustomer.Document := '987.654.321-00';
  Result.NewCustomer.Phone := '(11) 98888-7777';
  Result.ContactPhone := '(11) 98888-7777';
  Result.ReportedIssue := 'Não liga depois de molhar';
  Result.Priority := 'urgent';
  Result.PromisedAt := IncDay(Now, 3);
  SetLength(Result.Equipments, 1);
  Result.Equipments[0].EquipmentType := 'Celular';
  Result.Equipments[0].Brand := 'Motorola';
  Result.Equipments[0].Model := 'G8';
  Result.Equipments[0].Imei := '359876543210987';
  Result.Equipments[0].Accessories := 'Capa';
end;

procedure TServiceOrderTest.AnOrderNeedsCustomerIssueAndEquipment;
var
  D: TServiceOrderDraft;
begin
  AssertEquals('', CheckOrder(Draft));
  D := Draft;
  D.NewCustomer.Name := '';
  AssertTrue(Pos('cliente', CheckOrder(D)) > 0);
  D := Draft;
  D.NewCustomer.Document := '123';
  AssertTrue(Pos('CPF', CheckOrder(D)) > 0);
  D := Draft;
  D.ReportedIssue := '  ';
  AssertTrue(Pos('defeito', CheckOrder(D)) > 0);
  D := Draft;
  D.Equipments := nil;
  AssertTrue(Pos('equipamento', CheckOrder(D)) > 0);
  D := Draft;
  D.Equipments[0].EquipmentType := '';
  AssertTrue(Pos('tipo', CheckOrder(D)) > 0);
  D := Draft;
  D.PromisedAt := IncDay(Now, -1);
  AssertTrue(Pos('prazo', CheckOrder(D)) > 0);
  try
    SaveServiceOrder(FDb, D, 's1', '01');
    Fail('an order with a past date was saved');
  except
    on E: Exception do
      AssertTrue(E.Message, Pos('prazo', E.Message) > 0);
  end;
  AssertEquals('nothing queued', '0', Value('SELECT count(*) FROM outbox'));
end;

procedure TServiceOrderTest.AnOrderWithANewCustomerQueuesTheCustomerFirst;
var
  Saved: TSavedOrder;
  Body: TJSONObject;
begin
  Saved := SaveServiceOrder(FDb, Draft, 's1', '02');
  AssertEquals('D02-OS000001', Saved.Code);
  AssertEquals('partner,service_order', Value('SELECT group_concat(kind) FROM (SELECT kind FROM outbox ORDER BY created_at, rowid)'));
  AssertEquals('João Pereira', Value('SELECT name FROM partner WHERE id = ''' + Saved.CustomerId + ''''));
  AssertEquals('98765432100', Value('SELECT document FROM partner WHERE id = ''' + Saved.CustomerId + ''''));
  Body := TJSONObject(GetJSON(Value('SELECT body FROM outbox WHERE kind = ''partner''')));
  try
    AssertEquals('individual', Body.Get('personType', ''));
    AssertTrue(Body.Get('isCustomer', False));
    AssertEquals('(11) 98888-7777', Body.Get('mobile', ''));
  finally
    Body.Free;
  end;
  Body := TJSONObject(GetJSON(Value('SELECT body FROM outbox WHERE kind = ''service_order''')));
  try
    AssertEquals(Saved.Id, Body.Get('id', ''));
    AssertEquals(Saved.CustomerId, Body.Get('customerId', ''));
    AssertEquals('s1', Body.Get('storeId', ''));
    AssertEquals('urgent', Body.Get('priority', ''));
    AssertEquals('Motorola', Body.Arrays['equipments'].Objects[0].Get('brand', ''));
    AssertTrue('no serial: null', Body.Arrays['equipments'].Objects[0].Find('serialNumber').JSONType = jtNull);
    AssertTrue(Body.Get('offlineAt', '') <> '');
    AssertTrue(Body.Get('promisedAt', '') <> '');
    AssertFalse('the code is the API''s', Body.Find('code') <> nil);
  finally
    Body.Free;
  end;
  AssertEquals('open', Value('SELECT status FROM service_order WHERE id = ''' + Saved.Id + ''''));
  AssertEquals('D02-OS000001', Value('SELECT code FROM service_order WHERE id = ''' + Saved.Id + ''''));
  AssertEquals('D02-OS000002', SaveServiceOrder(FDb, Draft, 's1', '02').Code);
end;

procedure TServiceOrderTest.AnOrderOfAKnownCustomer;
var
  D: TServiceOrderDraft;
  Saved: TSavedOrder;
begin
  D := Draft;
  D.CustomerId := 'c1';
  D.CustomerName := 'Maria Souza';
  Saved := SaveServiceOrder(FDb, D, 's1', '01');
  AssertEquals('c1', Saved.CustomerId);
  AssertEquals('only the order', 'service_order', Value('SELECT group_concat(kind) FROM outbox'));
  AssertEquals('1', Value('SELECT count(*) FROM partner'));
end;

procedure TServiceOrderTest.TheListFindsByCodeCustomerAndSerial;
var
  Rows: TOrderRows;
  Saved: TSavedOrder;
begin
  Rows := FindOrders(FDb, '', '', 's1');
  AssertEquals('only the store', 2, Length(Rows));
  AssertEquals('newest first', 'OS-000041', Rows[0].Code);
  AssertEquals('Maria Souza', Rows[0].CustomerName);
  AssertEquals('Celular Samsung A10', Rows[0].Equipment);
  AssertEquals('high', Rows[0].Priority);
  AssertEquals(1, Length(FindOrders(FDb, '', 'active', 's1')));
  AssertEquals(1, Length(FindOrders(FDb, '', 'delivered', 's1')));
  AssertEquals('by serial', 'o1', FindOrders(FDb, 'R58M', '', 's1')[0].Id);
  AssertEquals('by IMEI', 'o1', FindOrders(FDb, '3512345', '', 's1')[0].Id);
  AssertEquals('by equipment', 'o2', FindOrders(FDb, 'dell', '', 's1')[0].Id);
  AssertEquals('by code', 1, Length(FindOrders(FDb, '000040', '', 's1')));
  AssertEquals('by customer', 2, Length(FindOrders(FDb, 'maria', '', 's1')));
  AssertEquals(0, Length(FindOrders(FDb, '%', '', 's1')));
  Saved := SaveServiceOrder(FDb, Draft, 's1', '01');
  Rows := FindOrders(FDb, '', 'active', 's1');
  AssertEquals(2, Length(Rows));
  AssertEquals(Saved.Id, Rows[0].Id);
  AssertTrue('waits in the queue', Rows[0].Pending);
  AssertEquals('João Pereira', Rows[0].CustomerName);
  AssertFalse(Rows[1].Pending);
end;

procedure TServiceOrderTest.TheDetailAndTheIntakeReceipt;
var
  Order: TJSONObject;
  Lines: TStringList;
  Text: string;
  I: Integer;
  D: TServiceOrderDraft;
begin
  AssertNull(OrderDetail(FDb, 'nada'));
  Order := OrderDetail(FDb, 'o1');
  try
    Lines := DetailLines(Order);
    try
      Text := Lines.Text;
      AssertTrue(Pos('OS OS-000041', Text) > 0);
      AssertTrue(Pos('Situação: Em andamento', Text) > 0);
      AssertTrue(Pos('Prioridade: Alta', Text) > 0);
      AssertTrue(Pos('Cliente: Maria Souza', Text) > 0);
      AssertTrue(Pos('Trocar a tela', Text) > 0);
      AssertTrue(Pos('IMEI: 351234567890123', Text) > 0);
      AssertTrue(Pos('R$ 120,00', Text) > 0);
    finally
      Lines.Free;
    end;
  finally
    Order.Free;
  end;
  D := Draft;
  D.ReportedIssue := 'Não liga depois de molhar; o cliente diz que caiu na piscina e ficou uma hora sem secar';
  Lines := IntakeLines('Assistência Demo', 'Loja Centro', 'D01-OS000007', True, EncodeDateTime(2026, 11, 24, 9, 15, 0, 0), D);
  try
    Text := Lines.Text;
    AssertTrue(Pos('OS D01-OS000007 (provisório)', Text) > 0);
    AssertTrue(Pos('Entrada 24/11/2026 09:15', Text) > 0);
    AssertTrue(Pos('Cliente: João Pereira', Text) > 0);
    AssertTrue(Pos('1. Celular Motorola G8', Text) > 0);
    AssertTrue(Pos('IMEI: 359876543210987', Text) > 0);
    AssertTrue(Pos('Assinatura do cliente', Text) > 0);
    for I := 0 to Lines.Count - 1 do
      AssertTrue('line ' + IntToStr(I) + ' fits', Length(UTF8Decode(Lines[I])) <= ReceiptWidth);
  finally
    Lines.Free;
  end;
end;

procedure TServiceOrderTest.TheStockByWarehouse;
var
  Rows: TStockRows;
begin
  Rows := StockOf(FDb, 'p1');
  AssertEquals(2, Length(Rows));
  AssertEquals('the default first', 'Loja', Rows[0].Warehouse);
  AssertEquals('3', Rows[0].Quantity);
  AssertEquals('1', Rows[0].Reserved);
  AssertEquals('2', Rows[0].Available);
  AssertEquals('Assistência', Rows[1].Warehouse);
  AssertEquals(0, Length(StockOf(FDb, 'nada')));
end;

procedure TServiceOrderTest.TheQueueSendsTheCustomerThenTheOrder;
var
  Fake: TFakeApi;
  Tokens: TTokens;
  Api: TApiClient;
  Engine: TSyncEngine;
  Answer: TJSONData;
  Body: TJSONObject;
  Saved: TSavedOrder;
begin
  Fake := TFakeApi.Create;
  Tokens := TTokens.Create;
  Api := TApiClient.Create(Fake.Url, Tokens);
  Engine := TSyncEngine.Create(FDb, Api);
  try
    Body := TJSONObject.Create(['email', 'dono@loja.test', 'password', 'senha123']);
    try
      Answer := Api.Post('/auth/signin', Body, False);
      Tokens.SetTokens(TJSONObject(Answer).Get('accessToken', ''), TJSONObject(Answer).Get('refreshToken', ''));
      Answer.Free;
    finally
      Body.Free;
    end;
    Saved := SaveServiceOrder(FDb, Draft, 's1', '01');
    AssertEquals(2, Engine.Push);
    AssertEquals('partners', Fake.Posts.Names[0]);
    AssertEquals('service-orders', Fake.Posts.Names[1]);
    AssertEquals('the final code', 'V-2', Value('SELECT code FROM service_order WHERE id = ''' + Saved.Id + ''''));
    AssertEquals('0', Value('SELECT count(*) FROM outbox WHERE status <> ''sent'''));
  finally
    Engine.Free;
    Api.Free;
    Tokens.Free;
    Fake.Free;
  end;
end;

initialization
  RegisterTest(TServiceOrderTest);

end.
