{ The tables the sync mirrors (docs/12 §3.1, §7): for each entity of GET /v1/sync/changes, its table
  (the same name), the columns the screens filter by and the field of the JSON each one comes from.
  A record is kept whole in json, as the API answered it, so a screen reads what it needs from there. }
unit uMirror;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, sqldb, uDb;

type
  TColumnKind = (ckText, ckBool);

  TMirrorColumn = record
    Name, Field: string;
    Kind: TColumnKind;
  end;

  TMirror = record
    Entity: string;
    Columns: array of TMirrorColumn;
  end;

  { The statements of a page of changes: prepared once per table, committed together. }
  TMirrorWriter = class
  private
    FDb: TLocalDb;
    FUpserts, FDeletes: TStringList; // entity -> TSQLQuery
    function UpsertOf(const Entity: string): TSQLQuery;
    function DeleteOf(const Entity: string): TSQLQuery;
  public
    constructor Create(ADb: TLocalDb);
    destructor Destroy; override;
    { False when the entity is not one this app keeps (a newer API): it is skipped. }
    function Upsert(const Entity: string; Data: TJSONObject): Boolean;
    function Delete(const Entity, Id: string): Boolean;
  end;

{ The mirror of the entity, or nil. }
function MirrorOf(const Entity: string): TMirror;
function IsMirrored(const Entity: string): Boolean;
{ Every entity, in the order of the references (the order of the API). }
function MirroredEntities: TStringArray;
{ Empties every mirrored table (a 410 sync_reset: everything loads again). }
procedure ClearMirrors(Db: TLocalDb);

implementation

const
  // entity: column=field:kind, ... (field defaults to the column, kind to text)
  Definitions: array[0..12] of string = (
    'store: name',
    'warehouse: store_id=storeId, code, name, is_default=isDefault:b, active:b',
    'category: parent_id=parentId, name, active:b',
    'unit: code',
    'brand: name',
    'payment_method: name, kind, available_in_pos=availableInPos:b, active:b',
    'payment_term: name, active:b',
    'product: kind, sku, barcode, name, category_id=categoryId, sale_price=salePrice, active:b',
    'stock_balance: product_id=productId, warehouse_id=warehouseId, store_id=storeId, quantity, available',
    'partner: document, name, active:b',
    'cash_session: store_id=storeId, operator_id=operatorId, status',
    'sales_order: code, status, store_id=storeId, customer_id=customerId, issue_date=issueDate, total, stock_review=stockReview:b',
    'service_order: code, status, store_id=storeId, customer_id=customerId, opened_at=openedAt'
  );

var
  Mirrors: array of TMirror;

procedure Load;
var
  I, J: Integer;
  Entity, Rest, Part, Name, Field: string;
  Parts: TStringArray;
  Column: TMirrorColumn;
begin
  SetLength(Mirrors, Length(Definitions));
  for I := 0 to High(Definitions) do
  begin
    Entity := Trim(Copy(Definitions[I], 1, Pos(':', Definitions[I]) - 1));
    Rest := Copy(Definitions[I], Pos(':', Definitions[I]) + 1, MaxInt);
    Mirrors[I].Entity := Entity;
    Parts := Rest.Split([',']);
    SetLength(Mirrors[I].Columns, Length(Parts));
    for J := 0 to High(Parts) do
    begin
      Part := Trim(Parts[J]);
      Column.Kind := ckText;
      if Part.EndsWith(':b') then
      begin
        Column.Kind := ckBool;
        SetLength(Part, Length(Part) - 2);
      end;
      if Pos('=', Part) > 0 then
      begin
        Name := Copy(Part, 1, Pos('=', Part) - 1);
        Field := Copy(Part, Pos('=', Part) + 1, MaxInt);
      end
      else
      begin
        Name := Part;
        Field := Part;
      end;
      Column.Name := Name;
      Column.Field := Field;
      Mirrors[I].Columns[J] := Column;
    end;
  end;
end;

function IndexOfMirror(const Entity: string): Integer;
var
  I: Integer;
begin
  for I := 0 to High(Mirrors) do
    if Mirrors[I].Entity = Entity then
      Exit(I);
  Result := -1;
end;

function MirrorOf(const Entity: string): TMirror;
var
  I: Integer;
begin
  I := IndexOfMirror(Entity);
  if I < 0 then
    raise Exception.CreateFmt('Entidade sem espelho: %s', [Entity]);
  Result := Mirrors[I];
end;

function IsMirrored(const Entity: string): Boolean;
begin
  Result := IndexOfMirror(Entity) >= 0;
end;

function MirroredEntities: TStringArray;
var
  I: Integer;
begin
  Result := nil;
  SetLength(Result, Length(Mirrors));
  for I := 0 to High(Mirrors) do
    Result[I] := Mirrors[I].Entity;
end;

procedure ClearMirrors(Db: TLocalDb);
var
  Entity: string;
  Q: TSQLQuery;
begin
  for Entity in MirroredEntities do
  begin
    Q := Db.Query('DELETE FROM ' + Entity);
    try
      Q.ExecSQL;
    finally
      Q.Free;
    end;
  end;
  Db.Commit;
end;

{ TMirrorWriter }

constructor TMirrorWriter.Create(ADb: TLocalDb);
begin
  FDb := ADb;
  FUpserts := TStringList.Create;
  FUpserts.OwnsObjects := True;
  FDeletes := TStringList.Create;
  FDeletes.OwnsObjects := True;
end;

destructor TMirrorWriter.Destroy;
begin
  FUpserts.Free;
  FDeletes.Free;
  inherited Destroy;
end;

function TMirrorWriter.UpsertOf(const Entity: string): TSQLQuery;
var
  I: Integer;
  Mirror: TMirror;
  Names, Values, Sets: string;
  Column: TMirrorColumn;
begin
  I := FUpserts.IndexOf(Entity);
  if I >= 0 then
    Exit(TSQLQuery(FUpserts.Objects[I]));
  Mirror := MirrorOf(Entity);
  Names := 'id';
  Values := ':id';
  Sets := '';
  for Column in Mirror.Columns do
  begin
    Names := Names + ', ' + Column.Name;
    Values := Values + ', :' + Column.Name;
    Sets := Sets + Column.Name + ' = excluded.' + Column.Name + ', ';
  end;
  Result := FDb.Query(Format('INSERT INTO %s (%s, json) VALUES (%s, :json) ON CONFLICT (id) DO UPDATE SET %sjson = excluded.json',
    [Entity, Names, Values, Sets]));
  FUpserts.AddObject(Entity, Result);
end;

function TMirrorWriter.DeleteOf(const Entity: string): TSQLQuery;
var
  I: Integer;
begin
  I := FDeletes.IndexOf(Entity);
  if I >= 0 then
    Exit(TSQLQuery(FDeletes.Objects[I]));
  Result := FDb.Query('DELETE FROM ' + Entity + ' WHERE id = :id');
  FDeletes.AddObject(Entity, Result);
end;

function TMirrorWriter.Upsert(const Entity: string; Data: TJSONObject): Boolean;
var
  Q: TSQLQuery;
  Column: TMirrorColumn;
  Value: TJSONData;
begin
  if not IsMirrored(Entity) then
    Exit(False);
  Q := UpsertOf(Entity);
  Q.ParamByName('id').AsString := Data.Get('id', '');
  for Column in MirrorOf(Entity).Columns do
  begin
    Value := Data.Find(Column.Field);
    if (Value = nil) or (Value.JSONType = jtNull) then
      Q.ParamByName(Column.Name).Clear
    else if Column.Kind = ckBool then
      Q.ParamByName(Column.Name).AsInteger := Ord(Value.AsBoolean)
    else
      Q.ParamByName(Column.Name).AsString := Value.AsString;
  end;
  Q.ParamByName('json').AsString := Data.AsJSON;
  Q.ExecSQL;
  Result := True;
end;

function TMirrorWriter.Delete(const Entity, Id: string): Boolean;
var
  Q: TSQLQuery;
begin
  if not IsMirrored(Entity) then
    Exit(False);
  Q := DeleteOf(Entity);
  Q.ParamByName('id').AsString := Id;
  Q.ExecSQL;
  Result := True;
end;

initialization
  Load;

end.
