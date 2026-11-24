{ The sale at the counter (docs/12 §4.1): the items, the customer, the discount and the payments,
  priced from what the sync brought down, and saved here first, online or not: the sale, its place
  in the queue, a provisional code (D<station>-<n>) and the stock taken from the local balance, in
  one transaction. The sync sends it (POST /sales-orders with the id of here, channel desktop,
  offlineAt and complete), and the answer of the API (the final code) replaces it. }
unit uSale;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, uDb, uApi, uSaleMath;

const
  { The discount a seller gives without sales.discount_override (docs/04 §11.1; a setting later). }
  MaxDiscountWithoutApproval: TPercent = 1000;

type
  TSaleItem = record
    ProductId, Name, Sku: string;
    Quantity: TQuantity;
    UnitPrice: TMoney;
    DiscountPercent: TPercent;
    AllowFraction: Boolean;
  end;

  TSalePayment = record
    MethodId, MethodName: string;
    Amount: TMoney;
    { What the customer handed over, on a method that gives change; 0 otherwise. }
    Received: TMoney;
    Installments: Integer;
  end;

  TPaymentMethod = record
    Id, Name, Kind: string;
    AllowsChange: Boolean;
    MaxInstallments: Integer;
  end;
  TPaymentMethods = array of TPaymentMethod;

  TProductInfo = record
    Id, Name, Sku, Barcode, CategoryId: string;
    Price: TMoney;
    Promo, AllowFraction, ControlsStock: Boolean;
    Available: TQuantity;
  end;
  TProductInfos = array of TProductInfo;

  TCustomerInfo = record
    Id, Name, Document: string;
  end;
  TCustomerInfos = array of TCustomerInfo;

  TCategoryInfo = record
    Id, Name: string;
  end;
  TCategoryInfos = array of TCategoryInfo;

  TSaleDraft = class
  private
    FItems: array of TSaleItem;
    FPayments: array of TSalePayment;
    function GetItem(Index: Integer): TSaleItem;
    function GetPayment(Index: Integer): TSalePayment;
  public
    Customer: TCustomerInfo;
    DiscountMode: TGeneralDiscount;
    { Cents (gdAmount) or hundredths of a point (gdPercent). }
    Discount: Int64;
    procedure Clear;
    { One more of the same line (one without its own discount), or a new line. }
    procedure Add(const Product: TProductInfo; Quantity: TQuantity = 10000);
    procedure SetQuantity(Index: Integer; Quantity: TQuantity);
    procedure SetLineDiscount(Index: Integer; Percent: TPercent);
    procedure Remove(Index: Integer);
    function Count: Integer;
    function Totals: TTotals;
    procedure AddPayment(const Method: TPaymentMethod; Amount, Received: TMoney; Installments: Integer = 1);
    procedure RemovePayment(Index: Integer);
    procedure ClearPayments;
    function PaymentCount: Integer;
    function Paid: TMoney;
    function Remaining: TMoney;
    function Change: TMoney;
    { The body of POST /sales-orders (the caller frees it). }
    function Body(const Id, StoreId: string; OfflineAt: TDateTime): TJSONObject;
    property Items[Index: Integer]: TSaleItem read GetItem; default;
    property Payments[Index: Integer]: TSalePayment read GetPayment;
  end;

  TSavedSale = record
    Id, Code: string;
    Total, Change: TMoney;
  end;

{ The price of a product now: the promotion within its dates, else the sale price. }
function CurrentPrice(Product: TJSONObject; Now: TDateTime; out Promo: Boolean): TMoney;
{ The products to sell: active, by name, SKU or barcode (Text empty: all of the category), with
  the stock available in the store. }
function FindProducts(Db: TLocalDb; const Text, CategoryId, StoreId: string; Limit: Integer = 60): TProductInfos;
{ The one product of an exact barcode or SKU (what a reader types), or False. }
function ProductByCode(Db: TLocalDb; const Code, StoreId: string; out Product: TProductInfo): Boolean;
function FindCustomers(Db: TLocalDb; const Text: string; Limit: Integer = 30): TCustomerInfos;
{ The active categories that have a product to sell, by name. }
function Categories(Db: TLocalDb): TCategoryInfos;
{ Opens the cash of the operator in the store on the API (online only: docs/12 §4.1) and keeps
  the session here, so the sales start at once; the cash account is the one of the store, or the
  first of the company. Answers the id of the session. }
function OpenCash(Db: TLocalDb; Api: TApiClient; const StoreId: string; Opening: TMoney): string;
{ The methods of the PDV, in their order. }
function PosPaymentMethods(Db: TLocalDb): TPaymentMethods;
{ The open cash session of the operator in the store, or ''. }
function OpenCashSession(Db: TLocalDb; const StoreId, OperatorId: string): string;
{ Saves the sale and queues it; Station is the number of this computer (two digits). }
function SaveSale(Db: TLocalDb; Draft: TSaleDraft; const StoreId, Station: string): TSavedSale;
{ The next number of a counter of this computer kept in meta, inside the transaction of the
  caller (TLocalDb.Meta and SetMeta commit). }
function NextSequence(Db: TLocalDb; const Key: string): Integer;
{ A record made here into the queue, inside the transaction of the caller (TSyncEngine.Enqueue
  commits). }
procedure QueueRecord(Db: TLocalDb; const Kind, EntityId: string; Body: TJSONObject);
{ Now in UTC, ISO with the Z. }
function IsoNow: string;

implementation

uses
  DateUtils, sqldb, jsonparser, uUuid, uSyncEngine, uMirror;

function IsoNow: string;
begin
  Result := FormatDateTime('yyyy-mm-dd"T"hh:nn:ss"Z"', LocalTimeToUniversal(Now));
end;

{ TSaleDraft }

function TSaleDraft.GetItem(Index: Integer): TSaleItem;
begin
  Result := FItems[Index];
end;

function TSaleDraft.GetPayment(Index: Integer): TSalePayment;
begin
  Result := FPayments[Index];
end;

procedure TSaleDraft.Clear;
begin
  FItems := nil;
  FPayments := nil;
  Customer := Default(TCustomerInfo);
  DiscountMode := gdAmount;
  Discount := 0;
end;

procedure TSaleDraft.Add(const Product: TProductInfo; Quantity: TQuantity);
var
  I: Integer;
begin
  for I := 0 to High(FItems) do
    if (FItems[I].ProductId = Product.Id) and (FItems[I].DiscountPercent = 0) then
    begin
      Inc(FItems[I].Quantity, Quantity);
      Exit;
    end;
  I := Length(FItems);
  SetLength(FItems, I + 1);
  FItems[I].ProductId := Product.Id;
  FItems[I].Name := Product.Name;
  FItems[I].Sku := Product.Sku;
  FItems[I].Quantity := Quantity;
  FItems[I].UnitPrice := Product.Price;
  FItems[I].DiscountPercent := 0;
  FItems[I].AllowFraction := Product.AllowFraction;
end;

procedure TSaleDraft.SetQuantity(Index: Integer; Quantity: TQuantity);
begin
  if Quantity <= 0 then
    Remove(Index)
  else
  begin
    // A product sold by the unit takes whole quantities only
    if not FItems[Index].AllowFraction then
      Quantity := (Quantity div 10000) * 10000;
    if Quantity <= 0 then
      Quantity := 10000;
    FItems[Index].Quantity := Quantity;
  end;
end;

procedure TSaleDraft.SetLineDiscount(Index: Integer; Percent: TPercent);
begin
  if Percent < 0 then
    Percent := 0;
  if Percent > 10000 then
    Percent := 10000;
  FItems[Index].DiscountPercent := Percent;
end;

procedure TSaleDraft.Remove(Index: Integer);
begin
  Delete(FItems, Index, 1);
end;

function TSaleDraft.Count: Integer;
begin
  Result := Length(FItems);
end;

function TSaleDraft.Totals: TTotals;
var
  Lines: TLinesValues;
  I: Integer;
begin
  Lines := nil;
  SetLength(Lines, Length(FItems));
  for I := 0 to High(FItems) do
  begin
    Lines[I].Quantity := FItems[I].Quantity;
    Lines[I].UnitPrice := FItems[I].UnitPrice;
    Lines[I].DiscountPercent := FItems[I].DiscountPercent;
  end;
  Result := ComputeTotals(Lines, DiscountMode, Discount);
end;

procedure TSaleDraft.AddPayment(const Method: TPaymentMethod; Amount, Received: TMoney; Installments: Integer);
var
  I: Integer;
begin
  I := Length(FPayments);
  SetLength(FPayments, I + 1);
  FPayments[I].MethodId := Method.Id;
  FPayments[I].MethodName := Method.Name;
  FPayments[I].Amount := Amount;
  // Only a method that gives change takes more than its amount (rowsToPayments of the frontend)
  if Method.AllowsChange and (Received > Amount) then
    FPayments[I].Received := Received
  else
    FPayments[I].Received := 0;
  if Installments < 1 then
    Installments := 1;
  if (Method.MaxInstallments > 0) and (Installments > Method.MaxInstallments) then
    Installments := Method.MaxInstallments;
  FPayments[I].Installments := Installments;
end;

procedure TSaleDraft.RemovePayment(Index: Integer);
begin
  Delete(FPayments, Index, 1);
end;

procedure TSaleDraft.ClearPayments;
begin
  FPayments := nil;
end;

function TSaleDraft.PaymentCount: Integer;
begin
  Result := Length(FPayments);
end;

function TSaleDraft.Paid: TMoney;
var
  P: TSalePayment;
begin
  Result := 0;
  for P in FPayments do
    Inc(Result, P.Amount);
end;

function TSaleDraft.Remaining: TMoney;
begin
  Result := Totals.Total - Paid;
end;

function TSaleDraft.Change: TMoney;
var
  P: TSalePayment;
begin
  Result := 0;
  for P in FPayments do
    if P.Received > P.Amount then
      Inc(Result, P.Received - P.Amount);
end;

function TSaleDraft.Body(const Id, StoreId: string; OfflineAt: TDateTime): TJSONObject;
var
  Lines, Pays: TJSONArray;
  Item: TSaleItem;
  P: TSalePayment;
  Row: TJSONObject;
begin
  Lines := TJSONArray.Create;
  for Item in FItems do
    Lines.Add(TJSONObject.Create(['productId', Item.ProductId, 'quantity', QuantityText(Item.Quantity),
      'unitPrice', MoneyText(Item.UnitPrice), 'discountPercent', PercentText(Item.DiscountPercent), 'notes', TJSONNull.Create]));
  Pays := TJSONArray.Create;
  for P in FPayments do
  begin
    Row := TJSONObject.Create(['paymentMethodId', P.MethodId, 'amount', MoneyText(P.Amount), 'installments', P.Installments]);
    if P.Received > 0 then
      Row.Add('receivedAmount', MoneyText(P.Received))
    else
      Row.Add('receivedAmount', TJSONNull.Create);
    Pays.Add(Row);
  end;
  Result := TJSONObject.Create(['id', Id, 'channel', 'desktop', 'storeId', StoreId]);
  if Customer.Id <> '' then
    Result.Add('customerId', Customer.Id)
  else
    Result.Add('customerId', TJSONNull.Create);
  Result.Add('items', Lines);
  if DiscountMode = gdPercent then
  begin
    Result.Add('discountPercent', PercentText(Discount));
    Result.Add('generalDiscountAmount', '0.00');
  end
  else
  begin
    Result.Add('discountPercent', '0.00');
    Result.Add('generalDiscountAmount', MoneyText(Discount));
  end;
  Result.Add('freightAmount', '0.00');
  Result.Add('otherAmount', '0.00');
  Result.Add('offlineAt', FormatDateTime('yyyy-mm-dd"T"hh:nn:ss"Z"', LocalTimeToUniversal(OfflineAt)));
  Result.Add('complete', True);
  Result.Add('payments', Pays);
end;

{ The queries of the local tables }

function MoneyOf(Data: TJSONObject; const Name: string): TMoney;
var
  Value: TJSONData;
begin
  Value := Data.Find(Name);
  if (Value = nil) or (Value.JSONType = jtNull) then
    Exit(0);
  Result := ParseMoney(Value.AsString);
end;

function InstantOf(Data: TJSONObject; const Name: string; out At: TDateTime): Boolean;
var
  Value: TJSONData;
begin
  Value := Data.Find(Name);
  Result := (Value <> nil) and (Value.JSONType = jtString) and TryISO8601ToDate(Value.AsString, At, True);
  if Result then
    At := UniversalTimeToLocal(At);
end;

function CurrentPrice(Product: TJSONObject; Now: TDateTime; out Promo: Boolean): TMoney;
var
  Starts, Ends: TDateTime;
  Value: TJSONData;
begin
  Value := Product.Find('promoPrice');
  Promo := (Value <> nil) and (Value.JSONType <> jtNull) and (Value.AsString <> '');
  if Promo and InstantOf(Product, 'promoStartsAt', Starts) and (Starts > Now) then
    Promo := False;
  if Promo and InstantOf(Product, 'promoEndsAt', Ends) and (Ends < Now) then
    Promo := False;
  if Promo then
    Result := MoneyOf(Product, 'promoPrice')
  else
    Result := MoneyOf(Product, 'salePrice');
end;

function Escaped(const Text: string): string;
begin
  // For LIKE ... ESCAPE '!'
  Result := StringReplace(StringReplace(StringReplace(Text, '!', '!!', [rfReplaceAll]), '%', '!%', [rfReplaceAll]),
    '_', '!_', [rfReplaceAll]);
end;

function ReadProduct(Q: TSQLQuery): TProductInfo;
var
  Data: TJSONObject;
begin
  Result := Default(TProductInfo);
  Data := TJSONObject(GetJSON(Q.FieldByName('json').AsString));
  try
    Result.Id := Q.FieldByName('id').AsString;
    Result.Name := Q.FieldByName('name').AsString;
    Result.Sku := Q.FieldByName('sku').AsString;
    Result.Barcode := Q.FieldByName('barcode').AsString;
    Result.CategoryId := Q.FieldByName('category_id').AsString;
    Result.Price := CurrentPrice(Data, Now, Result.Promo);
    Result.AllowFraction := Data.Get('allowFraction', False);
    Result.ControlsStock := Data.Get('controlsStock', True) and (Data.Get('kind', 'product') = 'product');
    Result.Available := 0;
    if not Q.FieldByName('available').IsNull then
      Result.Available := ParseQuantity(Q.FieldByName('available').AsString);
  finally
    Data.Free;
  end;
end;

const
  ProductSelect = 'SELECT p.id, p.name, p.sku, p.barcode, p.category_id, p.json, ' +
    '(SELECT b.available FROM stock_balance b JOIN warehouse w ON w.id = b.warehouse_id ' +
    ' WHERE b.product_id = p.id AND w.store_id = :store ORDER BY w.is_default DESC LIMIT 1) AS available ' +
    'FROM product p WHERE p.active = 1 ';

function FindProducts(Db: TLocalDb; const Text, CategoryId, StoreId: string; Limit: Integer): TProductInfos;
var
  Q: TSQLQuery;
  Sql: string;
  N: Integer;
begin
  Result := nil;
  Sql := ProductSelect;
  if Text <> '' then
    Sql := Sql + 'AND (p.name LIKE :text ESCAPE ''!'' OR p.sku LIKE :text ESCAPE ''!'' OR p.barcode = :code) ';
  if CategoryId <> '' then
    Sql := Sql + 'AND p.category_id = :category ';
  Sql := Sql + 'ORDER BY p.name COLLATE NOCASE LIMIT :limit';
  Q := Db.Query(Sql);
  try
    Q.ParamByName('store').AsString := StoreId;
    if Text <> '' then
    begin
      Q.ParamByName('text').AsString := '%' + Escaped(Text) + '%';
      Q.ParamByName('code').AsString := Text;
    end;
    if CategoryId <> '' then
      Q.ParamByName('category').AsString := CategoryId;
    Q.ParamByName('limit').AsInteger := Limit;
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N] := ReadProduct(Q);
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function ProductByCode(Db: TLocalDb; const Code, StoreId: string; out Product: TProductInfo): Boolean;
var
  Q: TSQLQuery;
begin
  Product := Default(TProductInfo);
  Q := Db.Query(ProductSelect + 'AND (p.barcode = :code OR p.sku = :code) ORDER BY p.barcode = :code DESC LIMIT 1');
  try
    Q.ParamByName('store').AsString := StoreId;
    Q.ParamByName('code').AsString := Trim(Code);
    Q.Open;
    Result := not Q.EOF;
    if Result then
      Product := ReadProduct(Q);
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function FindCustomers(Db: TLocalDb; const Text: string; Limit: Integer): TCustomerInfos;
var
  Q: TSQLQuery;
  Digits: string;
  C: Char;
  N: Integer;
begin
  Result := nil;
  Digits := '';
  for C in Text do
    if C in ['0'..'9'] then
      Digits := Digits + C;
  Q := Db.Query('SELECT id, name, document FROM partner WHERE active = 1 AND (name LIKE :text ESCAPE ''!'' ' +
    'OR (:digits <> '''' AND document LIKE :digits || ''%'')) ORDER BY name COLLATE NOCASE LIMIT :limit');
  try
    Q.ParamByName('text').AsString := '%' + Escaped(Trim(Text)) + '%';
    Q.ParamByName('digits').AsString := Digits;
    Q.ParamByName('limit').AsInteger := Limit;
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Id := Q.Fields[0].AsString;
      Result[N].Name := Q.Fields[1].AsString;
      Result[N].Document := Q.Fields[2].AsString;
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function Categories(Db: TLocalDb): TCategoryInfos;
var
  Q: TSQLQuery;
  N: Integer;
begin
  Result := nil;
  Q := Db.Query('SELECT c.id, c.name FROM category c WHERE c.active = 1 AND EXISTS ' +
    '(SELECT 1 FROM product p WHERE p.category_id = c.id AND p.active = 1) ORDER BY c.name COLLATE NOCASE');
  try
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Id := Q.Fields[0].AsString;
      Result[N].Name := Q.Fields[1].AsString;
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function OpenCash(Db: TLocalDb; Api: TApiClient; const StoreId: string; Opening: TMoney): string;
var
  Accounts, Answer: TJSONData;
  Account: string;
  I: Integer;
  Row: TJSONObject;
  Body: TJSONObject;
  Writer: TMirrorWriter;
begin
  Account := '';
  Accounts := Api.Get('/financial-accounts?kind=cash&active=true&size=100');
  try
    if Accounts.JSONType = jtArray then
      for I := 0 to Accounts.Count - 1 do
      begin
        Row := TJSONObject(Accounts.Items[I]);
        // The account of this store wins over one of the company (storeId null)
        if (Row.Find('storeId') <> nil) and (Row.Find('storeId').JSONType = jtString) then
        begin
          if Row.Strings['storeId'] = StoreId then
          begin
            Account := Row.Get('id', '');
            Break;
          end;
        end
        else if Account = '' then
          Account := Row.Get('id', '');
      end;
  finally
    Accounts.Free;
  end;
  if Account = '' then
    raise Exception.Create('A empresa não tem conta do tipo caixa: cadastre uma em Financeiro > Contas.');
  Body := TJSONObject.Create(['storeId', StoreId, 'financialAccountId', Account, 'openingAmount', MoneyText(Opening)]);
  try
    Answer := Api.Post('/cash-sessions/open', Body);
  finally
    Body.Free;
  end;
  try
    Result := TJSONObject(Answer).Get('id', '');
    Writer := TMirrorWriter.Create(Db);
    try
      Writer.Upsert('cash_session', TJSONObject(Answer));
      Db.Commit;
    finally
      Writer.Free;
    end;
  finally
    Answer.Free;
  end;
end;

function PosPaymentMethods(Db: TLocalDb): TPaymentMethods;
var
  Q: TSQLQuery;
  Data: TJSONObject;
  N: Integer;
begin
  Result := nil;
  Q := Db.Query('SELECT id, name, kind, json FROM payment_method WHERE active = 1 AND available_in_pos = 1 ' +
    'ORDER BY json_extract(json, ''$.sortOrder''), name COLLATE NOCASE');
  try
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Id := Q.Fields[0].AsString;
      Result[N].Name := Q.Fields[1].AsString;
      Result[N].Kind := Q.Fields[2].AsString;
      Data := TJSONObject(GetJSON(Q.Fields[3].AsString));
      try
        Result[N].AllowsChange := Data.Get('allowsChange', False);
        Result[N].MaxInstallments := Data.Get('maxInstallments', 1);
      finally
        Data.Free;
      end;
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function OpenCashSession(Db: TLocalDb; const StoreId, OperatorId: string): string;
var
  Q: TSQLQuery;
begin
  Q := Db.Query('SELECT id FROM cash_session WHERE store_id = :store AND operator_id = :operator AND status = ''open'' ' +
    'ORDER BY json_extract(json, ''$.openedAt'') DESC LIMIT 1');
  try
    Q.ParamByName('store').AsString := StoreId;
    Q.ParamByName('operator').AsString := OperatorId;
    Q.Open;
    if Q.EOF then
      Result := ''
    else
      Result := Q.Fields[0].AsString;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function NextSequence(Db: TLocalDb; const Key: string): Integer;
var
  Q: TSQLQuery;
begin
  Q := Db.Query('SELECT value FROM meta WHERE key = :key');
  try
    Q.ParamByName('key').AsString := Key;
    Q.Open;
    if Q.EOF then
      Result := 1
    else
      Result := StrToIntDef(Q.Fields[0].AsString, 0) + 1;
    Q.Close;
  finally
    Q.Free;
  end;
  Q := Db.Query('INSERT INTO meta (key, value) VALUES (:key, :n) ON CONFLICT (key) DO UPDATE SET value = excluded.value');
  try
    Q.ParamByName('key').AsString := Key;
    Q.ParamByName('n').AsString := IntToStr(Result);
    Q.ExecSQL;
  finally
    Q.Free;
  end;
end;

{ The stock the sale takes from the default warehouse of the store, until the sync brings the
  balance of the API. }
procedure TakeStock(Db: TLocalDb; Draft: TSaleDraft; const StoreId: string);
var
  Q, Update: TSQLQuery;
  I: Integer;
  Data: TJSONObject;
  Quantity, Available: TQuantity;
begin
  for I := 0 to Draft.Count - 1 do
  begin
    Q := Db.Query('SELECT b.id, b.quantity, b.available, b.json, p.json AS product FROM stock_balance b ' +
      'JOIN warehouse w ON w.id = b.warehouse_id JOIN product p ON p.id = b.product_id ' +
      'WHERE b.product_id = :product AND w.store_id = :store ORDER BY w.is_default DESC LIMIT 1');
    try
      Q.ParamByName('product').AsString := Draft[I].ProductId;
      Q.ParamByName('store').AsString := StoreId;
      Q.Open;
      if not Q.EOF then
      begin
        Data := TJSONObject(GetJSON(Q.FieldByName('product').AsString));
        try
          if not Data.Get('controlsStock', True) or (Data.Get('kind', 'product') <> 'product') then
          begin
            Q.Close;
            Continue;
          end;
        finally
          Data.Free;
        end;
        Quantity := ParseQuantity(Q.FieldByName('quantity').AsString) - Draft[I].Quantity;
        Available := ParseQuantity(Q.FieldByName('available').AsString) - Draft[I].Quantity;
        Data := TJSONObject(GetJSON(Q.FieldByName('json').AsString));
        try
          Data.Strings['quantity'] := QuantityText(Quantity);
          Data.Strings['available'] := QuantityText(Available);
          Update := Db.Query('UPDATE stock_balance SET quantity = :q, available = :a, json = :json WHERE id = :id');
          try
            Update.ParamByName('q').AsString := QuantityText(Quantity);
            Update.ParamByName('a').AsString := QuantityText(Available);
            Update.ParamByName('json').AsString := Data.AsJSON;
            Update.ParamByName('id').AsString := Q.FieldByName('id').AsString;
            Update.ExecSQL;
          finally
            Update.Free;
          end;
        finally
          Data.Free;
        end;
      end;
      Q.Close;
    finally
      Q.Free;
    end;
  end;
end;

procedure QueueRecord(Db: TLocalDb; const Kind, EntityId: string; Body: TJSONObject);
var
  Q: TSQLQuery;
begin
  OutboxPath(Kind);
  Q := Db.Query('INSERT INTO outbox (id, kind, entity_id, body, created_at) VALUES (:id, :kind, :entity, :body, :at)');
  try
    Q.ParamByName('id').AsString := NewUuidV7;
    Q.ParamByName('kind').AsString := Kind;
    Q.ParamByName('entity').AsString := EntityId;
    Q.ParamByName('body').AsString := Body.AsJSON;
    Q.ParamByName('at').AsString := UtcStamp;
    Q.ExecSQL;
  finally
    Q.Free;
  end;
end;

function SaveSale(Db: TLocalDb; Draft: TSaleDraft; const StoreId, Station: string): TSavedSale;
var
  Body, Local: TJSONObject;
  Totals: TTotals;
  Q: TSQLQuery;
  At: TDateTime;
begin
  if Draft.Count = 0 then
    raise Exception.Create('A venda não tem itens.');
  Totals := Draft.Totals;
  if Draft.Remaining <> 0 then
    raise Exception.Create('Os pagamentos não fecham o total da venda.');
  At := Now;
  Result.Id := NewUuidV7;
  Result.Total := Totals.Total;
  Result.Change := Draft.Change;
  Body := Draft.Body(Result.Id, StoreId, At);
  try
    try
      Result.Code := Format('D%s-%.6d', [Station, NextSequence(Db, 'sale_number')]);
      // The local record, as the screens read it until the API answers
      Local := TJSONObject(Body.Clone);
      try
        Local.Delete('complete');
        Local.Add('code', Result.Code);
        Local.Add('status', 'completed');
        Local.Add('issueDate', FormatDateTime('yyyy-mm-dd', At));
        Local.Add('subtotal', MoneyText(Totals.Subtotal));
        Local.Add('discountAmount', MoneyText(Totals.Discount));
        Local.Add('total', MoneyText(Totals.Total));
        Local.Add('changeAmount', MoneyText(Result.Change));
        Local.Add('customerName', Draft.Customer.Name);
        Local.Add('provisional', True);
        Q := Db.Query('INSERT INTO sales_order (id, code, status, store_id, customer_id, issue_date, total, stock_review, json) ' +
          'VALUES (:id, :code, ''completed'', :store, :customer, :day, :total, 0, :json)');
        try
          Q.ParamByName('id').AsString := Result.Id;
          Q.ParamByName('code').AsString := Result.Code;
          Q.ParamByName('store').AsString := StoreId;
          if Draft.Customer.Id <> '' then
            Q.ParamByName('customer').AsString := Draft.Customer.Id
          else
            Q.ParamByName('customer').Clear;
          Q.ParamByName('day').AsString := FormatDateTime('yyyy-mm-dd', At);
          Q.ParamByName('total').AsString := MoneyText(Totals.Total);
          Q.ParamByName('json').AsString := Local.AsJSON;
          Q.ExecSQL;
        finally
          Q.Free;
        end;
      finally
        Local.Free;
      end;
      TakeStock(Db, Draft, StoreId);
      QueueRecord(Db, 'sales_order', Result.Id, Body);
      Db.Commit;
    except
      Db.Connection.Transaction.Rollback;
      raise;
    end;
  finally
    Body.Free;
  end;
end;

end.
