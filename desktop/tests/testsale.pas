{ The sale of the PDV (docs/12 §4.1, §8): the totals with the examples of the API (the same of the
  tests of the frontend), the text of money, the promotion, the draft, the sale saved and queued
  with its provisional code and the stock taken, the searches, the receipt and the sale sent by the
  queue as the API takes it. }
unit testSale;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry, uDb, uSale, uSaleMath;

type
  TSaleMathTest = class(TTestCase)
  published
    procedure TheTotalsMatchTheApi;
    procedure DiscountsInPercentFreightAndOther;
    procedure FractionsAndTheCentsOfFloats;
    procedure TheTextOfMoney;
  end;

  TSaleTest = class(TTestCase)
  private
    FDir: string;
    FDb: TLocalDb;
    function Value(const Sql: string): string;
    function Coffee: TProductInfo;
    function Cash: TPaymentMethod;
    function Card: TPaymentMethod;
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure ThePromotionCountsWithinItsDates;
    procedure TheDraftAddsAndPays;
    procedure TheBodyIsWhatTheApiTakes;
    procedure ASaleIsSavedQueuedAndTakesTheStock;
    procedure ASaleMustBePaidInFull;
    procedure TheSearchesFindByNameCodeAndDocument;
    procedure TheReceiptSaysWhatWasSold;
    procedure TheQueueSendsTheSale;
  end;

implementation

uses
  fpjson, jsonparser, sqldb, DateUtils, testCore, testFakeApi, uApi, uMirror, uSyncEngine, uReceipt;

function Line(const Quantity, Price: string; const Percent: string = '0'): TLineValues;
begin
  Result.Quantity := ParseQuantity(Quantity);
  Result.UnitPrice := ParseMoney(Price);
  Result.DiscountPercent := ParsePercent(Percent);
end;

{ TSaleMathTest }

procedure TSaleMathTest.TheTotalsMatchTheApi;
var
  T: TTotals;
begin
  // The answer of the API for 2 x 33,80 + 2 x 37,93 with R$ 5,00 off: 143,46 - 5,00 = 138,46
  T := ComputeTotals([Line('2', '33.80'), Line('2', '37.93')], gdAmount, ParseMoney('5'));
  AssertEquals('143.46', MoneyText(T.Subtotal));
  AssertEquals('5.00', MoneyText(T.Discount));
  AssertEquals('138.46', MoneyText(T.Total));
end;

procedure TSaleMathTest.DiscountsInPercentFreightAndOther;
var
  T: TTotals;
begin
  T := ComputeTotals([Line('3', '10.00', '10')], gdPercent, ParsePercent('50'), ParseMoney('12.50'), ParseMoney('1'));
  // 30,00 - 3,00 = 27,00; 50% of the items = 13,50; + 13,50 of freight and other
  AssertEquals(3000, T.Lines[0].Gross);
  AssertEquals(300, T.Lines[0].Discount);
  AssertEquals(2700, T.Lines[0].Total);
  AssertEquals(1350, T.General);
  AssertEquals('27.00', MoneyText(T.Total));
  AssertEquals('55%', FormatPercent(DiscountPercentOf(T)));
end;

procedure TSaleMathTest.FractionsAndTheCentsOfFloats;
begin
  AssertEquals(5, ComputeTotals([Line('0,5', '0.10')], gdAmount, 0).Total);
  AssertEquals(30, ComputeTotals([Line('3', '0.10')], gdAmount, 0).Total);
  AssertEquals(101, ParseMoney('1.005'));
  AssertEquals(0, ParseMoney(''));
  // 1,5 kg at 7,99: 11,985 -> 11,99
  AssertEquals(1199, ComputeTotals([Line('1,5', '7.99')], gdAmount, 0).Total);
end;

procedure TSaleMathTest.TheTextOfMoney;
begin
  AssertEquals(1234, ParseMoney('12,34'));
  AssertEquals(1234, ParseMoney('12.34'));
  AssertEquals(123456, ParseMoney('R$ 1.234,56'));
  AssertEquals(123456, ParseMoney('1,234.56'));
  AssertEquals(123456700, ParseMoney('1.234.567'));
  AssertEquals(1200, ParseMoney('12'));
  AssertEquals('R$ 1.234,56', FormatMoney(123456));
  AssertEquals('0,05', FormatMoney(5, False));
  AssertEquals('-R$ 2,00', FormatMoney(-200));
  AssertEquals('1.5000', QuantityText(15000));
  AssertEquals('1,5', FormatQuantity(15000));
  AssertEquals('2', FormatQuantity(20000));
  AssertEquals('12.50', PercentText(1250));
  try
    ParseMoney('doze');
    Fail('a word became money');
  except
    on EConvertError do
      ;
  end;
end;

{ TSaleTest }

procedure TSaleTest.SetUp;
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
  FDb := TLocalDb.Create(FDir + 'sale.db');
  Writer := TMirrorWriter.Create(FDb);
  try
    Put('store', '{"id":"s1","name":"Loja Centro"}');
    Put('warehouse', '{"id":"w1","storeId":"s1","code":"01","name":"Loja","isDefault":true,"active":true}');
    Put('warehouse', '{"id":"w2","storeId":"s2","code":"02","name":"Outra","isDefault":true,"active":true}');
    Put('product', '{"id":"p1","kind":"product","sku":"CAFE-1","barcode":"7891000100103","name":"Café 500 g",' +
      '"salePrice":"18.90","promoPrice":null,"controlsStock":true,"allowFraction":false,"active":true,"categoryId":"c1"}');
    Put('product', '{"id":"p2","kind":"product","sku":"QUEIJO","barcode":null,"name":"Queijo minas (kg)",' +
      '"salePrice":"49.90","controlsStock":true,"allowFraction":true,"active":true,"categoryId":"c2"}');
    Put('product', '{"id":"p3","kind":"service","sku":"ENTREGA","name":"Entrega","salePrice":"10.00","active":true}');
    Put('product', '{"id":"p4","kind":"product","sku":"VELHO","name":"Café antigo","salePrice":"1.00","active":false}');
    Put('stock_balance', '{"id":"b1","productId":"p1","warehouseId":"w1","storeId":"s1","quantity":"10.0000","available":"8.0000"}');
    Put('stock_balance', '{"id":"b2","productId":"p1","warehouseId":"w2","storeId":"s2","quantity":"50.0000","available":"50.0000"}');
    Put('partner', '{"id":"c1","name":"Maria Souza","document":"12345678909","active":true}');
    Put('partner', '{"id":"c2","name":"José Lima","document":"98765432100","active":true}');
    Put('payment_method', '{"id":"m1","name":"Dinheiro","kind":"cash","allowsChange":true,"maxInstallments":1,' +
      '"availableInPos":true,"active":true,"sortOrder":1}');
    Put('payment_method', '{"id":"m2","name":"Crédito","kind":"credit_card","allowsChange":false,"maxInstallments":6,' +
      '"availableInPos":true,"active":true,"sortOrder":2}');
    Put('payment_method', '{"id":"m3","name":"Boleto","kind":"bank_slip","allowsChange":false,"maxInstallments":1,' +
      '"availableInPos":false,"active":true,"sortOrder":3}');
    Put('cash_session', '{"id":"k1","storeId":"s1","operatorId":"u1","status":"open","openedAt":"2026-11-24T08:00:00Z"}');
    FDb.Commit;
  finally
    Writer.Free;
  end;
end;

procedure TSaleTest.TearDown;
begin
  FDb.Free;
  RemoveDir(FDir);
end;

function TSaleTest.Value(const Sql: string): string;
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

function TSaleTest.Coffee: TProductInfo;
begin
  AssertTrue(ProductByCode(FDb, '7891000100103', 's1', Result));
end;

function TSaleTest.Cash: TPaymentMethod;
begin
  Result := PosPaymentMethods(FDb)[0];
end;

function TSaleTest.Card: TPaymentMethod;
begin
  Result := PosPaymentMethods(FDb)[1];
end;

procedure TSaleTest.ThePromotionCountsWithinItsDates;
var
  P: TJSONObject;
  Promo: Boolean;
  At: TDateTime;
begin
  At := EncodeDateTime(2026, 11, 24, 12, 0, 0, 0);
  P := TJSONObject(GetJSON('{"salePrice":"10.00","promoPrice":"8.00","promoStartsAt":"2026-11-20T00:00:00Z",' +
    '"promoEndsAt":"2026-11-30T23:59:59Z"}'));
  try
    AssertEquals(800, CurrentPrice(P, At, Promo));
    AssertTrue(Promo);
    AssertEquals('before', 1000, CurrentPrice(P, EncodeDate(2026, 11, 1), Promo));
    AssertFalse(Promo);
    AssertEquals('after', 1000, CurrentPrice(P, EncodeDate(2026, 12, 5), Promo));
    P.Delete('promoStartsAt');
    P.Delete('promoEndsAt');
    AssertEquals('no dates: always', 800, CurrentPrice(P, At, Promo));
    P.Nulls['promoPrice'] := True;
    AssertEquals(1000, CurrentPrice(P, At, Promo));
  finally
    P.Free;
  end;
end;

procedure TSaleTest.TheDraftAddsAndPays;
var
  Draft: TSaleDraft;
  Cheese: TProductInfo;
begin
  Draft := TSaleDraft.Create;
  try
    Draft.Add(Coffee);
    Draft.Add(Coffee);
    AssertEquals('one line', 1, Draft.Count);
    AssertEquals(20000, Draft[0].Quantity);
    // By the unit: a fraction is cut; by the kilo it is kept
    Draft.SetQuantity(0, ParseQuantity('2,7'));
    AssertEquals(20000, Draft[0].Quantity);
    AssertTrue(ProductByCode(FDb, 'QUEIJO', 's1', Cheese));
    Draft.Add(Cheese, ParseQuantity('0,350'));
    AssertEquals(3500, Draft[1].Quantity);
    // 2 x 18,90 + 0,35 x 49,90 = 37,80 + 17,47 = 55,27
    AssertEquals('55.27', MoneyText(Draft.Totals.Total));
    Draft.DiscountMode := gdAmount;
    Draft.Discount := ParseMoney('5,27');
    AssertEquals('50.00', MoneyText(Draft.Totals.Total));
    // R$ 20,00 on the card, R$ 30,00 in cash out of R$ 50,00 handed over
    Draft.AddPayment(Card, 2000, 5000, 3);
    AssertEquals('no change on the card', 0, Draft.Payments[0].Received);
    AssertEquals(3, Draft.Payments[0].Installments);
    Draft.AddPayment(Cash, 3000, 5000);
    AssertEquals(0, Draft.Remaining);
    AssertEquals(2000, Draft.Change);
    Draft.RemovePayment(1);
    AssertEquals(3000, Draft.Remaining);
    Draft.SetQuantity(0, 0);
    AssertEquals('removed at zero', 1, Draft.Count);
  finally
    Draft.Free;
  end;
end;

procedure TSaleTest.TheBodyIsWhatTheApiTakes;
var
  Draft: TSaleDraft;
  Body: TJSONObject;
begin
  Draft := TSaleDraft.Create;
  try
    Draft.Add(Coffee);
    Draft.SetLineDiscount(0, ParsePercent('10'));
    Draft.Customer.Id := 'c1';
    Draft.DiscountMode := gdPercent;
    Draft.Discount := ParsePercent('5');
    Draft.AddPayment(Cash, Draft.Totals.Total, 2000);
    Body := Draft.Body('o1', 's1', EncodeDateTime(2026, 11, 24, 10, 30, 0, 0));
    try
      AssertEquals('o1', Body.Get('id', ''));
      AssertEquals('desktop', Body.Get('channel', ''));
      AssertEquals('s1', Body.Get('storeId', ''));
      AssertEquals('c1', Body.Get('customerId', ''));
      AssertTrue(Body.Get('complete', False));
      AssertEquals('5.00', Body.Get('discountPercent', ''));
      AssertEquals('0.00', Body.Get('generalDiscountAmount', ''));
      AssertEquals('p1', Body.Arrays['items'].Objects[0].Get('productId', ''));
      AssertEquals('1.0000', Body.Arrays['items'].Objects[0].Get('quantity', ''));
      AssertEquals('18.90', Body.Arrays['items'].Objects[0].Get('unitPrice', ''));
      AssertEquals('10.00', Body.Arrays['items'].Objects[0].Get('discountPercent', ''));
      // 18,90 - 1,89 = 17,01; - 5% = 0,85 -> 16,16
      AssertEquals('16.16', Body.Arrays['payments'].Objects[0].Get('amount', ''));
      AssertEquals('20.00', Body.Arrays['payments'].Objects[0].Get('receivedAmount', ''));
      AssertEquals(1, Body.Arrays['payments'].Objects[0].Get('installments', 0));
      AssertTrue('offlineAt in UTC', Pos('Z', Body.Get('offlineAt', '')) > 0);
    finally
      Body.Free;
    end;
  finally
    Draft.Free;
  end;
end;

procedure TSaleTest.ASaleIsSavedQueuedAndTakesTheStock;
var
  Draft: TSaleDraft;
  Saved, Next: TSavedSale;
  Body: TJSONObject;
  Delivery: TProductInfo;
begin
  Draft := TSaleDraft.Create;
  try
    Draft.Add(Coffee, 30000);
    AssertTrue(ProductByCode(FDb, 'ENTREGA', 's1', Delivery));
    AssertFalse('a service has no stock', Delivery.ControlsStock);
    Draft.Add(Delivery);
    Draft.AddPayment(Cash, Draft.Totals.Total, 10000);
    Saved := SaveSale(FDb, Draft, 's1', '03');
    AssertEquals('D03-000001', Saved.Code);
    AssertEquals(6670, Saved.Total);
    AssertEquals(3330, Saved.Change);
    AssertEquals('D03-000001', Value('SELECT code FROM sales_order WHERE id = ''' + Saved.Id + ''''));
    AssertEquals('66.70', Value('SELECT total FROM sales_order'));
    AssertEquals('provisional', '1', Value('SELECT json_extract(json, ''$.provisional'') FROM sales_order'));
    // The stock of the store, not of the other one
    AssertEquals('5.0000', Value('SELECT available FROM stock_balance WHERE id = ''b1'''));
    AssertEquals('7.0000', Value('SELECT quantity FROM stock_balance WHERE id = ''b1'''));
    AssertEquals('50.0000', Value('SELECT available FROM stock_balance WHERE id = ''b2'''));
    // The queue has the body of the API
    AssertEquals('pending', Value('SELECT status FROM outbox'));
    AssertEquals(Saved.Id, Value('SELECT entity_id FROM outbox'));
    Body := TJSONObject(GetJSON(Value('SELECT body FROM outbox')));
    try
      AssertEquals('desktop', Body.Get('channel', ''));
      AssertEquals(2, Body.Arrays['items'].Count);
      AssertFalse('the code is the API''s', Body.Find('code') <> nil);
    finally
      Body.Free;
    end;
    Next := SaveSale(FDb, Draft, 's1', '03');
    AssertEquals('D03-000002', Next.Code);
    AssertEquals('2', Value('SELECT count(*) FROM outbox'));
  finally
    Draft.Free;
  end;
end;

procedure TSaleTest.ASaleMustBePaidInFull;
var
  Draft: TSaleDraft;
begin
  Draft := TSaleDraft.Create;
  try
    try
      SaveSale(FDb, Draft, 's1', '01');
      Fail('a sale without items was saved');
    except
      on E: Exception do
        AssertTrue(E.Message, Pos('itens', E.Message) > 0);
    end;
    Draft.Add(Coffee);
    Draft.AddPayment(Cash, 1000, 0);
    try
      SaveSale(FDb, Draft, 's1', '01');
      Fail('a sale paid in part was saved');
    except
      on E: Exception do
        AssertTrue(E.Message, Pos('pagamentos', E.Message) > 0);
    end;
    AssertEquals('0', Value('SELECT count(*) FROM sales_order'));
    AssertEquals('0', Value('SELECT count(*) FROM outbox'));
    AssertEquals('nothing taken', '8.0000', Value('SELECT available FROM stock_balance WHERE id = ''b1'''));
  finally
    Draft.Free;
  end;
end;

procedure TSaleTest.TheSearchesFindByNameCodeAndDocument;
var
  Products: TProductInfos;
  Customers: TCustomerInfos;
  Found: TProductInfo;
  Methods: TPaymentMethods;
begin
  Products := FindProducts(FDb, 'café', '', 's1');
  AssertEquals('the inactive one is not sold', 1, Length(Products));
  AssertEquals('8.0000', QuantityText(Products[0].Available));
  AssertEquals(3, Length(FindProducts(FDb, '', '', 's1')));
  AssertEquals(1, Length(FindProducts(FDb, '', 'c2', 's1')));
  AssertEquals(1, Length(FindProducts(FDb, '7891000100103', '', 's1')));
  AssertEquals(1, Length(FindProducts(FDb, 'cafe-', '', 's1')));
  AssertTrue(ProductByCode(FDb, 'CAFE-1', 's1', Found));
  AssertEquals('p1', Found.Id);
  AssertFalse(ProductByCode(FDb, 'NADA', 's1', Found));
  AssertFalse('a % is a letter', ProductByCode(FDb, '%', 's1', Found));
  Customers := FindCustomers(FDb, 'maria');
  AssertEquals(1, Length(Customers));
  AssertEquals('c1', Customers[0].Id);
  Customers := FindCustomers(FDb, '987.654');
  AssertEquals('by the document', 'c2', Customers[0].Id);
  Methods := PosPaymentMethods(FDb);
  AssertEquals('only those of the PDV', 2, Length(Methods));
  AssertEquals('Dinheiro', Methods[0].Name);
  AssertTrue(Methods[0].AllowsChange);
  AssertEquals(6, Methods[1].MaxInstallments);
  AssertEquals('k1', OpenCashSession(FDb, 's1', 'u1'));
  AssertEquals('', OpenCashSession(FDb, 's1', 'u2'));
end;

procedure TSaleTest.TheReceiptSaysWhatWasSold;
var
  Draft: TSaleDraft;
  Info: TReceiptInfo;
  Lines: TStringList;
  Text: string;
  I: Integer;
begin
  Draft := TSaleDraft.Create;
  try
    Draft.Add(Coffee, 20000);
    Draft.Customer.Name := 'Maria Souza';
    Draft.AddPayment(Cash, Draft.Totals.Total, 5000);
    Info := Default(TReceiptInfo);
    Info.Company := 'Loja Demo';
    Info.Store := 'Loja Centro';
    Info.OperatorName := 'Helena';
    Info.Code := 'D03-000124';
    Info.Provisional := True;
    Info.At := EncodeDateTime(2026, 11, 24, 10, 30, 0, 0);
    Lines := ReceiptLines(Info, Draft);
    try
      Text := Lines.Text;
      AssertTrue(Pos('Venda D03-000124 (provisório)', Text) > 0);
      AssertTrue(Pos('24/11/2026 10:30', Text) > 0);
      AssertTrue(Pos('Cliente: Maria Souza', Text) > 0);
      AssertTrue(Pos('Café 500 g', Text) > 0);
      AssertTrue(Pos('2 x 18,90', Text) > 0);
      AssertTrue(Pos('R$ 37,80', Text) > 0);
      AssertTrue('the change', Pos('R$ 12,20', Text) > 0);
      AssertTrue(Pos('Não é documento fiscal', Text) > 0);
      for I := 0 to Lines.Count - 1 do
        AssertTrue('line ' + IntToStr(I) + ' fits', Length(UTF8Decode(Lines[I])) <= ReceiptWidth);
    finally
      Lines.Free;
    end;
  finally
    Draft.Free;
  end;
end;

procedure TSaleTest.TheQueueSendsTheSale;
var
  Fake: TFakeApi;
  Tokens: TTokens;
  Api: TApiClient;
  Engine: TSyncEngine;
  Draft: TSaleDraft;
  Saved: TSavedSale;
  Answer: TJSONData;
  Body: TJSONObject;
begin
  Fake := TFakeApi.Create;
  Tokens := TTokens.Create;
  Api := TApiClient.Create(Fake.Url, Tokens);
  Engine := TSyncEngine.Create(FDb, Api);
  Draft := TSaleDraft.Create;
  try
    Body := TJSONObject.Create(['email', 'dono@loja.test', 'password', 'senha123']);
    try
      Answer := Api.Post('/auth/signin', Body, False);
      Tokens.SetTokens(TJSONObject(Answer).Get('accessToken', ''), TJSONObject(Answer).Get('refreshToken', ''));
      Answer.Free;
    finally
      Body.Free;
    end;
    Draft.Add(Coffee);
    Draft.AddPayment(Cash, Draft.Totals.Total, 0);
    Saved := SaveSale(FDb, Draft, 's1', '01');
    AssertEquals(1, Engine.Push);
    AssertEquals('sales-orders', Fake.Posts.Names[0]);
    AssertTrue(Pos('"complete" : true', Fake.Posts.ValueFromIndex[0]) > 0);
    // The final code of the API replaced the provisional one
    AssertEquals('V-1', Value('SELECT code FROM sales_order WHERE id = ''' + Saved.Id + ''''));
  finally
    Draft.Free;
    Engine.Free;
    Api.Free;
    Tokens.Free;
    Fake.Free;
  end;
end;

initialization
  RegisterTest(TSaleMathTest);
  RegisterTest(TSaleTest);

end.
