{ The sync of the local database with the API (docs/12 §3, §5.3), one step at a time and with no
  thread of its own (TSyncThread runs it; the tests drive it):
  - Pull: GET /v1/sync/changes from the cursor kept, page by page, each page and its cursor in one
    transaction; a 410 sync_reset empties the mirrors and loads everything again.
  - Push: the outbox in the order it was made (a new customer before its sale). Sent, the answer of
    the API (the final code) replaces the local record. A refusal (4xx) stops that item as a
    conflict, with the message of the API; a failure of the server (5xx, 408, 429) waits longer at
    each attempt and holds the ones after it, so the order is kept. No network raises
    ENetworkError: the app is offline. }
unit uSyncEngine;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, uDb, uApi, uMirror;

type
  TOutboxItem = record
    Id, Kind, EntityId, Status, Error, CreatedAt, NextTryAt: string;
    Attempts: Integer;
  end;
  TOutboxItems = array of TOutboxItem;

  TSyncEngine = class
  private
    FDb: TLocalDb;
    FApi: TApiClient;
    FPageSize: Integer;
    function Cursor: string;
    function ApplyPage(Page: TJSONObject): Integer;
    procedure ForgetOld;
    procedure MarkSent(const Item: TOutboxItem; Answer: TJSONData);
    procedure MarkConflict(const Item: TOutboxItem; E: EApiError);
    procedure MarkRetry(const Item: TOutboxItem; const Error: string);
  public
    constructor Create(ADb: TLocalDb; AApi: TApiClient);
    { The changes since the last pull, applied; how many. }
    function Pull: Integer;
    { What waits in the outbox, sent; how many went up. }
    function Push: Integer;
    { Puts a record made here in the queue (kind: sales_order, service_order or partner). }
    procedure Enqueue(const Kind, EntityId: string; Body: TJSONObject);
    function Pending: Integer;
    function Conflicts: Integer;
    { The queue, newest first: pending and conflicts, then the last ones sent. }
    function Items(Limit: Integer = 200): TOutboxItems;
    { A conflict goes back to the queue (after the operator fixed what the API refused). }
    procedure Retry(const Id: string);
    { A record never sent leaves the queue and the local tables. }
    procedure Discard(const Id: string);
    { The last pull that reached the API (UTC, ISO), or ''. }
    function SyncedAt: string;
    property PageSize: Integer read FPageSize write FPageSize;
  end;

{ The path of the POST of a kind of the outbox. }
function OutboxPath(const Kind: string): string;
{ Now in UTC, as the outbox keeps it (sorts as text). }
function UtcStamp(Offset: Integer = 0): string;

implementation

uses
  DateUtils, sqldb, uUuid;

const
  CursorKey = 'changes';
  // The sales and service orders older than this stay on the server (docs/12 §3.2)
  WindowDays = 90;

function OutboxPath(const Kind: string): string;
begin
  if Kind = 'sales_order' then
    Result := '/sales-orders'
  else if Kind = 'service_order' then
    Result := '/service-orders'
  else if Kind = 'partner' then
    Result := '/partners'
  else
    raise Exception.CreateFmt('Tipo de envio desconhecido: %s', [Kind]);
end;

function UtcStamp(Offset: Integer): string;
begin
  Result := FormatDateTime('yyyy-mm-dd"T"hh:nn:ss"Z"', IncSecond(LocalTimeToUniversal(Now), Offset));
end;

constructor TSyncEngine.Create(ADb: TLocalDb; AApi: TApiClient);
begin
  FDb := ADb;
  FApi := AApi;
  FPageSize := 500;
end;

function TSyncEngine.Cursor: string;
var
  Q: TSQLQuery;
begin
  Q := FDb.Query('SELECT cursor FROM sync_state WHERE entity = :entity');
  try
    Q.ParamByName('entity').AsString := CursorKey;
    Q.Open;
    if Q.EOF then
      Result := ''
    else
      Result := Q.Fields[0].AsString;
    Q.Close;
  finally
    Q.Free;
  end;
  FDb.Commit;
end;

function TSyncEngine.SyncedAt: string;
var
  Q: TSQLQuery;
begin
  Q := FDb.Query('SELECT synced_at FROM sync_state WHERE entity = :entity');
  try
    Q.ParamByName('entity').AsString := CursorKey;
    Q.Open;
    if Q.EOF then
      Result := ''
    else
      Result := Q.Fields[0].AsString;
    Q.Close;
  finally
    Q.Free;
  end;
  FDb.Commit;
end;

function TSyncEngine.ApplyPage(Page: TJSONObject): Integer;
var
  Writer: TMirrorWriter;
  Changes: TJSONArray;
  Change: TJSONObject;
  Data: TJSONData;
  Q: TSQLQuery;
  I: Integer;
begin
  Result := 0;
  Writer := TMirrorWriter.Create(FDb);
  try
    try
      Changes := Page.Get('changes', TJSONArray(nil));
      if Changes <> nil then
        for I := 0 to Changes.Count - 1 do
        begin
          Change := Changes.Objects[I];
          if Change.Get('op', '') = 'delete' then
          begin
            if Writer.Delete(Change.Get('entity', ''), Change.Get('id', '')) then
              Inc(Result);
          end
          else
          begin
            Data := Change.Find('data');
            if (Data is TJSONObject) and Writer.Upsert(Change.Get('entity', ''), TJSONObject(Data)) then
              Inc(Result);
          end;
        end;
      // The cursor goes with the rows it read: a page is applied whole or not at all
      Q := FDb.Query('INSERT INTO sync_state (entity, cursor, synced_at) VALUES (:entity, :cursor, :at) ' +
        'ON CONFLICT (entity) DO UPDATE SET cursor = excluded.cursor, synced_at = excluded.synced_at');
      try
        Q.ParamByName('entity').AsString := CursorKey;
        Q.ParamByName('cursor').AsString := Page.Get('cursor', '');
        Q.ParamByName('at').AsString := UtcStamp;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      FDb.Commit;
    except
      FDb.Connection.Transaction.Rollback;
      raise;
    end;
  finally
    Writer.Free;
  end;
end;

procedure TSyncEngine.ForgetOld;
var
  Q: TSQLQuery;
begin
  // Out of the window of the API: not deleted there, so forgotten here; never one still to send
  Q := FDb.Query('DELETE FROM sales_order WHERE issue_date < :day ' +
    'AND id NOT IN (SELECT entity_id FROM outbox WHERE status <> ''sent'')');
  try
    Q.ParamByName('day').AsString := FormatDateTime('yyyy-mm-dd', IncDay(Now, -WindowDays));
    Q.ExecSQL;
  finally
    Q.Free;
  end;
  Q := FDb.Query('DELETE FROM service_order WHERE status IN (''delivered'', ''cancelled'') AND opened_at < :at ' +
    'AND id NOT IN (SELECT entity_id FROM outbox WHERE status <> ''sent'')');
  try
    Q.ParamByName('at').AsString := UtcStamp(-WindowDays * 86400);
    Q.ExecSQL;
  finally
    Q.Free;
  end;
  FDb.Commit;
end;

function TSyncEngine.Pull: Integer;
var
  Since, Path: string;
  Page: TJSONData;
  More, Reset: Boolean;
begin
  Result := 0;
  Since := Cursor;
  Reset := False;
  repeat
    Path := Format('/sync/changes?limit=%d', [FPageSize]);
    if Since <> '' then
      Path := Path + '&since=' + UrlEncode(Since);
    try
      Page := FApi.Get(Path);
    except
      on E: EApiError do
      begin
        // The scope changed (a store, a permission) or the cursor is of another version: all again
        if (E.Status = 410) and not Reset then
        begin
          Reset := True;
          ClearMirrors(FDb);
          FDb.Execute('DELETE FROM sync_state WHERE entity = :entity', ['entity', CursorKey]);
          Since := '';
          More := True;
          Continue;
        end;
        raise;
      end;
    end;
    try
      if not (Page is TJSONObject) then
        raise Exception.Create('A API respondeu as mudanças num formato inesperado.');
      Inc(Result, ApplyPage(TJSONObject(Page)));
      Since := TJSONObject(Page).Get('cursor', '');
      More := TJSONObject(Page).Get('more', False);
    finally
      Page.Free;
    end;
  until not More;
  ForgetOld;
end;

procedure TSyncEngine.Enqueue(const Kind, EntityId: string; Body: TJSONObject);
begin
  OutboxPath(Kind);
  FDb.Execute('INSERT INTO outbox (id, kind, entity_id, body, created_at) VALUES (:id, :kind, :entity, :body, :at)',
    ['id', NewUuidV7, 'kind', Kind, 'entity', EntityId, 'body', Body.AsJSON, 'at', UtcStamp]);
end;

procedure TSyncEngine.MarkSent(const Item: TOutboxItem; Answer: TJSONData);
var
  Writer: TMirrorWriter;
  Q: TSQLQuery;
begin
  Writer := TMirrorWriter.Create(FDb);
  try
    try
      // The record as the API keeps it: the final code instead of the provisional one
      if Answer is TJSONObject then
        Writer.Upsert(Item.Kind, TJSONObject(Answer));
      Q := FDb.Query('UPDATE outbox SET status = ''sent'', sent_at = :at, error = NULL, attempts = attempts + 1 WHERE id = :id');
      try
        Q.ParamByName('at').AsString := UtcStamp;
        Q.ParamByName('id').AsString := Item.Id;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      FDb.Commit;
    except
      FDb.Connection.Transaction.Rollback;
      raise;
    end;
  finally
    Writer.Free;
  end;
end;

procedure TSyncEngine.MarkConflict(const Item: TOutboxItem; E: EApiError);
var
  Message: string;
  I: Integer;
begin
  Message := E.Message;
  for I := 0 to E.Fields.Count - 1 do
    Message := Message + LineEnding + E.Fields.ValueFromIndex[I];
  FDb.Execute('UPDATE outbox SET status = ''conflict'', error = :error, attempts = attempts + 1 WHERE id = :id',
    ['error', Message, 'id', Item.Id]);
end;

procedure TSyncEngine.MarkRetry(const Item: TOutboxItem; const Error: string);
var
  Wait: Integer;
begin
  // 5 s, 10 s, 20 s ... up to 5 minutes
  Wait := 5;
  if Item.Attempts > 0 then
    Wait := 5 shl Item.Attempts;
  if (Item.Attempts > 6) or (Wait > 300) then
    Wait := 300;
  FDb.Execute('UPDATE outbox SET attempts = attempts + 1, next_try_at = :next, error = :error WHERE id = :id',
    ['next', UtcStamp(Wait), 'error', Error, 'id', Item.Id]);
end;

function ReadItems(Db: TLocalDb; const Sql: string; Limit: Integer; const Id: string = ''): TOutboxItems;
var
  Q: TSQLQuery;
  N: Integer;
begin
  Result := nil;
  Q := Db.Query(Sql);
  try
    if Q.Params.FindParam('limit') <> nil then
      Q.ParamByName('limit').AsInteger := Limit;
    if Q.Params.FindParam('id') <> nil then
      Q.ParamByName('id').AsString := Id;
    Q.Open;
    N := 0;
    while not Q.EOF do
    begin
      SetLength(Result, N + 1);
      Result[N].Id := Q.FieldByName('id').AsString;
      Result[N].Kind := Q.FieldByName('kind').AsString;
      Result[N].EntityId := Q.FieldByName('entity_id').AsString;
      Result[N].Status := Q.FieldByName('status').AsString;
      Result[N].Error := Q.FieldByName('error').AsString;
      Result[N].CreatedAt := Q.FieldByName('created_at').AsString;
      Result[N].NextTryAt := Q.FieldByName('next_try_at').AsString;
      Result[N].Attempts := Q.FieldByName('attempts').AsInteger;
      Inc(N);
      Q.Next;
    end;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function BodyOf(Db: TLocalDb; const Id: string): string;
var
  Q: TSQLQuery;
begin
  Q := Db.Query('SELECT body FROM outbox WHERE id = :id');
  try
    Q.ParamByName('id').AsString := Id;
    Q.Open;
    Result := Q.Fields[0].AsString;
    Q.Close;
  finally
    Q.Free;
  end;
  Db.Commit;
end;

function TSyncEngine.Push: Integer;
var
  Due: TOutboxItems;
  Item: TOutboxItem;
  Body, Answer: TJSONData;
begin
  Result := 0;
  Due := ReadItems(FDb, 'SELECT * FROM outbox WHERE status = ''pending'' ORDER BY created_at, id', 0);
  for Item in Due do
  begin
    // One waiting for its next attempt holds the ones made after it
    if (Item.NextTryAt <> '') and (Item.NextTryAt > UtcStamp) then
      Exit;
    Body := GetJSON(BodyOf(FDb, Item.Id));
    try
      try
        Answer := FApi.Post(OutboxPath(Item.Kind), Body);
        try
          MarkSent(Item, Answer);
        finally
          Answer.Free;
        end;
        Inc(Result);
      except
        on E: EApiError do
        begin
          // The session is over: nothing goes until the operator signs in again
          if E.Status = 401 then
            raise;
          if (E.Status >= 500) or (E.Status = 408) or (E.Status = 429) then
          begin
            MarkRetry(Item, E.Message);
            Exit;
          end;
          MarkConflict(Item, E);
        end;
      end;
    finally
      Body.Free;
    end;
  end;
end;

function TSyncEngine.Pending: Integer;
begin
  Result := Length(ReadItems(FDb, 'SELECT * FROM outbox WHERE status = ''pending''', 0));
end;

function TSyncEngine.Conflicts: Integer;
begin
  Result := Length(ReadItems(FDb, 'SELECT * FROM outbox WHERE status = ''conflict''', 0));
end;

function TSyncEngine.Items(Limit: Integer): TOutboxItems;
begin
  Result := ReadItems(FDb, 'SELECT * FROM outbox ORDER BY CASE status WHEN ''conflict'' THEN 0 ' +
    'WHEN ''pending'' THEN 1 ELSE 2 END, created_at DESC LIMIT :limit', Limit);
end;

procedure TSyncEngine.Retry(const Id: string);
begin
  FDb.Execute('UPDATE outbox SET status = ''pending'', next_try_at = NULL, error = NULL WHERE id = :id AND status = ''conflict''',
    ['id', Id]);
end;

procedure TSyncEngine.Discard(const Id: string);
var
  Found: TOutboxItems;
  Q: TSQLQuery;
begin
  Found := ReadItems(FDb, 'SELECT * FROM outbox WHERE id = :id AND status <> ''sent''', 0, Id);
  if Length(Found) = 0 then
    Exit;
  try
    // Never sent: the record exists only here
    Q := FDb.Query('DELETE FROM ' + Found[0].Kind + ' WHERE id = :id');
    try
      Q.ParamByName('id').AsString := Found[0].EntityId;
      Q.ExecSQL;
    finally
      Q.Free;
    end;
    Q := FDb.Query('DELETE FROM outbox WHERE id = :id');
    try
      Q.ParamByName('id').AsString := Id;
      Q.ExecSQL;
    finally
      Q.Free;
    end;
    FDb.Commit;
  except
    FDb.Connection.Transaction.Rollback;
    raise;
  end;
end;

end.
