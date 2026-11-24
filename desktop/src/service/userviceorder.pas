{ The service orders (docs/12 §4.3): the list kept by the sync, the detail as the API answered it,
  and the opening at the counter, online or not: the customer (one kept here, or a new one that
  goes up first in the queue), the equipments, the issue, the priority and the promised date. The
  order is saved with a provisional code (D<station>-OS<n>) and its place in the queue in one
  transaction, and the intake receipt comes out with that code. The rest of the life of an order
  (diagnosis, approval, parts, completion, delivery) needs the connection in this phase. }
unit uServiceOrder;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, uDb;

type
  TEquipment = record
    EquipmentType, Brand, Model, SerialNumber, Imei, Accessories, Condition: string;
  end;
  TEquipments = array of TEquipment;

  TNewCustomer = record
    Name, Document, Phone: string;
  end;

  TServiceOrderDraft = record
    { A customer kept here (Id) or a new one (NewCustomer.Name). }
    CustomerId, CustomerName: string;
    NewCustomer: TNewCustomer;
    ContactPhone: string;
    ReportedIssue: string;
    { low, normal, high or urgent. }
    Priority: string;
    { 0: no date promised. }
    PromisedAt: TDateTime;
    Equipments: TEquipments;
  end;

  TSavedOrder = record
    Id, Code, CustomerId: string;
  end;

  TOrderRow = record
    Id, Code, Status, Priority, CustomerName, OpenedAt, PromisedAt, Equipment: string;
    Pending: Boolean;
  end;
  TOrderRows = array of TOrderRow;

  TStockRow = record
    Warehouse: string;
    Quantity, Reserved, Available: string;
  end;
  TStockRows = array of TStockRow;

function StatusLabel(const Status: string): string;
function PriorityLabel(const Priority: string): string;
{ What is wrong with the draft, '' when it can be saved. }
function CheckOrder(const Draft: TServiceOrderDraft): string;
{ The body of POST /service-orders (the caller frees it). }
function OrderBody(const Draft: TServiceOrderDraft; const Id, CustomerId, StoreId: string; OfflineAt: TDateTime): TJSONObject;
{ Saves the order (and the new customer before it) and queues them. }
function SaveServiceOrder(Db: TLocalDb; const Draft: TServiceOrderDraft; const StoreId, Station: string): TSavedOrder;
{ The orders of the store kept here, newest first: by code, customer, equipment, serial or IMEI;
  Status '' all, 'active' the ones not delivered nor cancelled. }
function FindOrders(Db: TLocalDb; const Text, Status, StoreId: string; Limit: Integer = 200): TOrderRows;
{ The order as the API answered it, with the name of the customer (the caller frees it), or nil. }
function OrderDetail(Db: TLocalDb; const Id: string): TJSONObject;
{ The text of the detail, for the screen and the copy. }
function DetailLines(Order: TJSONObject): TStringList;
{ The intake receipt. }
function IntakeLines(const Company, Store, Code: string; Provisional: Boolean; At: TDateTime;
  const Draft: TServiceOrderDraft): TStringList;
{ The stock of a product in each warehouse, the default one first. }
function StockOf(Db: TLocalDb; const ProductId: string): TStockRows;

implementation

uses
  DateUtils, sqldb, jsonparser, LazUTF8, uUuid, uMirror, uSale, uSaleMath, uReceipt;

function StatusLabel(const Status: string): string;
begin
  case Status of
    'open': Result := 'Aberta';
    'diagnosing': Result := 'Em diagnóstico';
    'awaiting_approval': Result := 'Aguardando aprovação';
    'approved': Result := 'Aprovada';
    'in_progress': Result := 'Em andamento';
    'awaiting_parts': Result := 'Aguardando peças';
    'completed': Result := 'Concluída';
    'delivered': Result := 'Entregue';
    'cancelled': Result := 'Cancelada';
  else
    Result := Status;
  end;
end;

function PriorityLabel(const Priority: string): string;
begin
  case Priority of
    'low': Result := 'Baixa';
    'high': Result := 'Alta';
    'urgent': Result := 'Urgente';
  else
    Result := 'Normal';
  end;
end;

function Digits(const Text: string): string;
var
  C: Char;
begin
  Result := '';
  for C in Text do
    if C in ['0'..'9'] then
      Result := Result + C;
end;

function CheckOrder(const Draft: TServiceOrderDraft): string;
var
  E: TEquipment;
  D: string;
begin
  Result := '';
  if (Draft.CustomerId = '') and (Trim(Draft.NewCustomer.Name) = '') then
    Exit('Escolha o cliente ou cadastre um novo.');
  if Draft.CustomerId = '' then
  begin
    D := Digits(Draft.NewCustomer.Document);
    if (D <> '') and (Length(D) <> 11) and (Length(D) <> 14) then
      Exit('O CPF tem 11 dígitos e o CNPJ 14.');
  end;
  if Trim(Draft.ReportedIssue) = '' then
    Exit('Descreva o defeito relatado.');
  if UTF8Length(Draft.ReportedIssue) > 5000 then
    Exit('O defeito passa de 5000 caracteres.');
  if Length(Draft.Equipments) = 0 then
    Exit('Informe pelo menos um equipamento.');
  for E in Draft.Equipments do
    if Trim(E.EquipmentType) = '' then
      Exit('Informe o tipo de cada equipamento (ex.: Celular).');
  if (Draft.PromisedAt <> 0) and (Draft.PromisedAt < Now) then
    Exit('O prazo prometido já passou.');
end;

function Iso(At: TDateTime): string;
begin
  Result := FormatDateTime('yyyy-mm-dd"T"hh:nn:ss"Z"', LocalTimeToUniversal(At));
end;

function Text(const Value: string): TJSONData;
begin
  if Trim(Value) = '' then
    Result := TJSONNull.Create
  else
    Result := TJSONString.Create(Trim(Value));
end;

function OrderBody(const Draft: TServiceOrderDraft; const Id, CustomerId, StoreId: string; OfflineAt: TDateTime): TJSONObject;
var
  List: TJSONArray;
  E: TEquipment;
  Priority: string;
begin
  List := TJSONArray.Create;
  for E in Draft.Equipments do
    List.Add(TJSONObject.Create(['equipmentType', Trim(E.EquipmentType), 'brand', Text(E.Brand), 'model', Text(E.Model),
      'serialNumber', Text(E.SerialNumber), 'imei', Text(E.Imei), 'accessories', Text(E.Accessories),
      'condition', Text(E.Condition)]));
  Priority := Draft.Priority;
  if Priority = '' then
    Priority := 'normal';
  Result := TJSONObject.Create(['id', Id, 'storeId', StoreId, 'customerId', CustomerId,
    'reportedIssue', Trim(Draft.ReportedIssue), 'priority', Priority, 'contactPhone', Text(Draft.ContactPhone)]);
  if Draft.PromisedAt <> 0 then
    Result.Add('promisedAt', Iso(Draft.PromisedAt))
  else
    Result.Add('promisedAt', TJSONNull.Create);
  Result.Add('equipments', List);
  Result.Add('offlineAt', Iso(OfflineAt));
end;

function SaveServiceOrder(Db: TLocalDb; const Draft: TServiceOrderDraft; const StoreId, Station: string): TSavedOrder;
var
  Problem: string;
  Customer, Body, Local: TJSONObject;
  Writer: TMirrorWriter;
  At: TDateTime;
  D: string;
begin
  Problem := CheckOrder(Draft);
  if Problem <> '' then
    raise Exception.Create(Problem);
  At := Now;
  Result.Id := NewUuidV7;
  Result.CustomerId := Draft.CustomerId;
  Customer := nil;
  Body := nil;
  Local := nil;
  Writer := TMirrorWriter.Create(Db);
  try
    try
      // The new customer goes first: the queue sends in order
      if Result.CustomerId = '' then
      begin
        Result.CustomerId := NewUuidV7;
        D := Digits(Draft.NewCustomer.Document);
        if Length(D) = 14 then
          Customer := TJSONObject.Create(['id', Result.CustomerId, 'personType', 'company'])
        else
          Customer := TJSONObject.Create(['id', Result.CustomerId, 'personType', 'individual']);
        Customer.Add('name', Trim(Draft.NewCustomer.Name));
        Customer.Add('document', Text(D));
        Customer.Add('mobile', Text(Draft.NewCustomer.Phone));
        Customer.Add('isCustomer', True);
        QueueRecord(Db, 'partner', Result.CustomerId, Customer);
        Customer.Add('active', True);
        Writer.Upsert('partner', Customer);
      end;
      Body := OrderBody(Draft, Result.Id, Result.CustomerId, StoreId, At);
      Result.Code := Format('D%s-OS%.6d', [Station, NextSequence(Db, 'service_order_number')]);
      QueueRecord(Db, 'service_order', Result.Id, Body);
      // The local record, as the screens read it until the API answers
      Local := TJSONObject(Body.Clone);
      Local.Add('code', Result.Code);
      Local.Add('status', 'open');
      Local.Add('openedAt', Iso(At));
      Local.Add('provisional', True);
      Writer.Upsert('service_order', Local);
      Db.Commit;
    except
      Db.Connection.Transaction.Rollback;
      raise;
    end;
  finally
    Local.Free;
    Body.Free;
    Customer.Free;
    Writer.Free;
  end;
end;

function Escaped(const Value: string): string;
begin
  Result := StringReplace(StringReplace(StringReplace(Value, '!', '!!', [rfReplaceAll]), '%', '!%', [rfReplaceAll]),
    '_', '!_', [rfReplaceAll]);
end;

function LocalOf(const Value: string; const Format: string): string;
var
  At: TDateTime;
begin
  Result := '';
  if (Value <> '') and TryISO8601ToDate(Value, At, True) then
    Result := FormatDateTime(Format, UniversalTimeToLocal(At));
end;

function FindOrders(Db: TLocalDb; const Text, Status, StoreId: string; Limit: Integer): TOrderRows;
var
  Q: TSQLQuery;
  Sql: string;
  N: Integer;
  Data: TJSONObject;
  Equipments: TJSONArray;
  E: TJSONObject;
begin
  Result := nil;
  Sql := 'SELECT o.id, o.code, o.status, o.opened_at, o.json, p.name AS customer, ' +
    '(SELECT count(*) FROM outbox x WHERE x.entity_id = o.id AND x.status <> ''sent'') AS pending ' +
    'FROM service_order o LEFT JOIN partner p ON p.id = o.customer_id WHERE o.store_id = :store ';
  if Status = 'active' then
    Sql := Sql + 'AND o.status NOT IN (''delivered'', ''cancelled'') '
  else if Status <> '' then
    Sql := Sql + 'AND o.status = :status ';
  if Trim(Text) <> '' then
    Sql := Sql + 'AND (o.code LIKE :text ESCAPE ''!'' OR p.name LIKE :text ESCAPE ''!'' OR EXISTS (SELECT 1 FROM ' +
      'json_each(o.json, ''$.equipments'') e WHERE json_extract(e.value, ''$.equipmentType'') LIKE :text ESCAPE ''!'' ' +
      'OR json_extract(e.value, ''$.brand'') LIKE :text ESCAPE ''!'' OR json_extract(e.value, ''$.model'') LIKE :text ESCAPE ''!'' ' +
      'OR json_extract(e.value, ''$.serialNumber'') LIKE :text ESCAPE ''!'' OR json_extract(e.value, ''$.imei'') LIKE :text ESCAPE ''!'')) ';
  Sql := Sql + 'ORDER BY o.opened_at DESC LIMIT :limit';
  Q := Db.Query(Sql);
  try
    Q.ParamByName('store').AsString := StoreId;
    if (Status <> '') and (Status <> 'active') then
      Q.ParamByName('status').AsString := Status;
    if Trim(Text) <> '' then
      Q.ParamByName('text').AsString := '%' + Escaped(Trim(Text)) + '%';
    Q.ParamByName('limit').AsInteger := Limit;
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Id := Q.FieldByName('id').AsString;
      Result[N].Code := Q.FieldByName('code').AsString;
      Result[N].Status := Q.FieldByName('status').AsString;
      Result[N].CustomerName := Q.FieldByName('customer').AsString;
      Result[N].OpenedAt := LocalOf(Q.FieldByName('opened_at').AsString, 'dd/mm/yyyy hh:nn');
      Result[N].Pending := Q.FieldByName('pending').AsInteger > 0;
      Data := TJSONObject(GetJSON(Q.FieldByName('json').AsString));
      try
        Result[N].Priority := Data.Get('priority', 'normal');
        if (Data.Find('promisedAt') <> nil) and (Data.Find('promisedAt').JSONType = jtString) then
          Result[N].PromisedAt := LocalOf(Data.Strings['promisedAt'], 'dd/mm/yyyy hh:nn');
        Equipments := nil;
        if (Data.Find('equipments') <> nil) and (Data.Find('equipments').JSONType = jtArray) then
          Equipments := Data.Arrays['equipments'];
        if (Equipments <> nil) and (Equipments.Count > 0) then
        begin
          E := Equipments.Objects[0];
          Result[N].Equipment := Trim(E.Get('equipmentType', '') + ' ' + E.Get('brand', '') + ' ' + E.Get('model', ''));
          if Equipments.Count > 1 then
            Result[N].Equipment := Result[N].Equipment + Format(' (+%d)', [Equipments.Count - 1]);
        end;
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

function OrderDetail(Db: TLocalDb; const Id: string): TJSONObject;
var
  Q: TSQLQuery;
begin
  Result := nil;
  Q := Db.Query('SELECT o.json, p.name, p.document FROM service_order o LEFT JOIN partner p ON p.id = o.customer_id WHERE o.id = :id');
  try
    Q.ParamByName('id').AsString := Id;
    Q.Open;
    if not Q.EOF then
    begin
      Result := TJSONObject(GetJSON(Q.Fields[0].AsString));
      Result.Strings['customerName'] := Q.Fields[1].AsString;
      Result.Strings['customerDocument'] := Q.Fields[2].AsString;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function Str(Data: TJSONObject; const Name: string): string;
var
  Value: TJSONData;
begin
  Value := Data.Find(Name);
  if (Value = nil) or (Value.JSONType in [jtNull, jtArray, jtObject]) then
    Result := ''
  else
    Result := Value.AsString;
end;

procedure AddField(Lines: TStrings; const Name, Value: string);
begin
  if Trim(Value) <> '' then
    Lines.Add(Name + ': ' + Value);
end;

function DetailLines(Order: TJSONObject): TStringList;
var
  I: Integer;
  List: TJSONArray;
  E: TJSONObject;
  Code: string;
begin
  Result := TStringList.Create;
  Code := Str(Order, 'code');
  if Order.Get('provisional', False) then
    Code := Code + ' (provisório, ainda na fila de envio)';
  Result.Add('OS ' + Code);
  AddField(Result, 'Situação', StatusLabel(Str(Order, 'status')));
  AddField(Result, 'Prioridade', PriorityLabel(Str(Order, 'priority')));
  AddField(Result, 'Cliente', Str(Order, 'customerName'));
  AddField(Result, 'Telefone', Str(Order, 'contactPhone'));
  AddField(Result, 'Aberta em', LocalOf(Str(Order, 'openedAt'), 'dd/mm/yyyy hh:nn'));
  AddField(Result, 'Prometida para', LocalOf(Str(Order, 'promisedAt'), 'dd/mm/yyyy hh:nn'));
  Result.Add('');
  Result.Add('Defeito relatado');
  Result.Add(Str(Order, 'reportedIssue'));
  if Str(Order, 'diagnosis') <> '' then
  begin
    Result.Add('');
    Result.Add('Diagnóstico');
    Result.Add(Str(Order, 'diagnosis'));
  end;
  if Str(Order, 'solution') <> '' then
  begin
    Result.Add('');
    Result.Add('Solução');
    Result.Add(Str(Order, 'solution'));
  end;
  if (Order.Find('equipments') <> nil) and (Order.Find('equipments').JSONType = jtArray) then
  begin
    List := Order.Arrays['equipments'];
    for I := 0 to List.Count - 1 do
    begin
      E := List.Objects[I];
      Result.Add('');
      Result.Add(Format('Equipamento %d: %s', [I + 1, Trim(Str(E, 'equipmentType') + ' ' + Str(E, 'brand') + ' ' + Str(E, 'model'))]));
      AddField(Result, '  Nº de série', Str(E, 'serialNumber'));
      AddField(Result, '  IMEI', Str(E, 'imei'));
      AddField(Result, '  Acessórios', Str(E, 'accessories'));
      AddField(Result, '  Estado', Str(E, 'condition'));
    end;
  end;
  if (Order.Find('items') <> nil) and (Order.Find('items').JSONType = jtArray) and (Order.Arrays['items'].Count > 0) then
  begin
    List := Order.Arrays['items'];
    Result.Add('');
    Result.Add('Peças e serviços');
    for I := 0 to List.Count - 1 do
    begin
      E := List.Objects[I];
      Result.Add(Format('  %s  %s x %s = %s', [Str(E, 'description'), FormatQuantity(ParseQuantity(Str(E, 'quantity'))),
        FormatMoney(ParseMoney(Str(E, 'unitPrice'))), FormatMoney(ParseMoney(Str(E, 'total')))]));
    end;
    AddField(Result, 'Total', FormatMoney(ParseMoney(Str(Order, 'total'))));
  end;
end;

procedure Wrap(Lines: TStrings; const Value: string);
var
  Rest: string;
  Cut: Integer;
begin
  Rest := Trim(Value);
  while UTF8Length(Rest) > ReceiptWidth do
  begin
    Cut := ReceiptWidth;
    while (Cut > 1) and (UTF8Copy(Rest, Cut + 1, 1) <> ' ') do
      Dec(Cut);
    if Cut <= 1 then
      Cut := ReceiptWidth;
    Lines.Add(UTF8Copy(Rest, 1, Cut));
    Rest := TrimLeft(UTF8Copy(Rest, Cut + 1, MaxInt));
  end;
  if Rest <> '' then
    Lines.Add(Rest);
end;

function IntakeLines(const Company, Store, Code: string; Provisional: Boolean; At: TDateTime;
  const Draft: TServiceOrderDraft): TStringList;
var
  Rule, Name: string;
  I: Integer;
  E: TEquipment;
begin
  Result := TStringList.Create;
  Rule := StringOfChar('-', ReceiptWidth);
  Wrap(Result, Company);
  if Store <> '' then
    Wrap(Result, Store);
  Result.Add(Rule);
  if Provisional then
    Result.Add('OS ' + Code + ' (provisório)')
  else
    Result.Add('OS ' + Code);
  Result.Add('Entrada ' + FormatDateTime('dd/mm/yyyy hh:nn', At));
  if Draft.PromisedAt <> 0 then
    Result.Add('Previsão ' + FormatDateTime('dd/mm/yyyy hh:nn', Draft.PromisedAt));
  Name := Draft.CustomerName;
  if Name = '' then
    Name := Draft.NewCustomer.Name;
  Wrap(Result, 'Cliente: ' + Name);
  if Draft.ContactPhone <> '' then
    Result.Add('Telefone: ' + Draft.ContactPhone);
  Result.Add(Rule);
  for I := 0 to High(Draft.Equipments) do
  begin
    E := Draft.Equipments[I];
    Wrap(Result, Format('%d. %s', [I + 1, Trim(E.EquipmentType + ' ' + E.Brand + ' ' + E.Model)]));
    if E.SerialNumber <> '' then
      Wrap(Result, '   Série: ' + E.SerialNumber);
    if E.Imei <> '' then
      Wrap(Result, '   IMEI: ' + E.Imei);
    if E.Accessories <> '' then
      Wrap(Result, '   Acessórios: ' + E.Accessories);
    if E.Condition <> '' then
      Wrap(Result, '   Estado: ' + E.Condition);
  end;
  Result.Add(Rule);
  Result.Add('Defeito relatado:');
  Wrap(Result, Draft.ReportedIssue);
  Result.Add(Rule);
  Wrap(Result, 'Apresente este comprovante para retirar o equipamento.');
  if Provisional then
    Wrap(Result, 'O número definitivo da OS sai quando ela chega no sistema.');
  Result.Add('');
  Result.Add('');
  Result.Add(StringOfChar('_', ReceiptWidth));
  Result.Add('Assinatura do cliente');
end;

function StockOf(Db: TLocalDb; const ProductId: string): TStockRows;
var
  Q: TSQLQuery;
  N: Integer;
begin
  Result := nil;
  Q := Db.Query('SELECT w.name, b.quantity, b.available, json_extract(b.json, ''$.reserved'') FROM stock_balance b ' +
    'LEFT JOIN warehouse w ON w.id = b.warehouse_id WHERE b.product_id = :product ' +
    'ORDER BY w.is_default DESC, w.name COLLATE NOCASE');
  try
    Q.ParamByName('product').AsString := ProductId;
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Warehouse := Q.Fields[0].AsString;
      if Result[N].Warehouse = '' then
        Result[N].Warehouse := '(depósito)';
      Result[N].Quantity := FormatQuantity(ParseQuantity(Q.Fields[1].AsString));
      Result[N].Available := FormatQuantity(ParseQuantity(Q.Fields[2].AsString));
      Result[N].Reserved := FormatQuantity(ParseQuantity(Q.Fields[3].AsString));
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

end.
