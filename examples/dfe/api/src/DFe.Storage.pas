unit DFe.Storage;
{ SQLite persistence for issued documents, events and idempotency keys. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, SyncObjs, DB, sqldb, sqlite3conn, sqlite3dyn, fpjson,
  DFe.Types, DFe.Log;

type
  TDFeStore = class
  private
    FConn: TSQLite3Connection;
    FTx: TSQLTransaction;
    FLock: TCriticalSection;
    FPath: string;
    procedure Open;
    procedure Migrate;
    function NewQuery(const ASQL: string): TSQLQuery;
    procedure StartTx;
    procedure CommitTx;
    procedure RollbackTx;
    function RowToDocument(Q: TSQLQuery): TDocument;
  public
    constructor Create(const APath: string);
    destructor Destroy; override;

    function Ping: Boolean;
    function InsertDocument(const ADoc: TDocument; const AXmlSent,
      APayloadHash, AIdempotencyKey: string): Int64;
    procedure ResetForRetry(const AId: Int64; const AXmlSent, APayloadHash,
      AIdempotencyKey, ARequestId: string);
    procedure FinishDocument(const AId: Int64; const AStatus: TDocStatus;
      const ACStat: Integer; const AXMotivo, AProtocolo, ACodigoVerificacao,
      ALink, AXmlResult, ABackend: string);
    procedure MarkError(const AId: Int64; const AMessage: string);
    procedure AddEvent(const ADocumentId: Int64; const AEventType: string;
      const ACStat: Integer; const AXMotivo, AProtocolo, AXml, ARequestId: string);

    function FindByChave(const AKind: TDFeKind; const AChave: string): TDocument;
    function FindById(const AId: Int64): TDocument;
    function FindByIdempotency(const AKind: TDFeKind; const AKey: string): TDocument;
    function ListDocuments(const AKind, AStatus: string;
      const ALimit, AOffset: Integer): TDocumentArray;
    function GetXmlSent(const AId: Int64): string;
    function GetXmlResult(const AId: Int64): string;
    function EventsAsJson(const AId: Int64): string;
    function StatsAsJson: string;

    property Path: string read FPath;
  end;

implementation

constructor TDFeStore.Create(const APath: string);
begin
  inherited Create;
  FPath := APath;
  FLock := TCriticalSection.Create;
  FConn := TSQLite3Connection.Create(nil);
  FConn.DatabaseName := APath;
  FTx := TSQLTransaction.Create(nil);
  FTx.DataBase := FConn;
  FConn.Transaction := FTx;
  Open;
  Migrate;
end;

destructor TDFeStore.Destroy;
begin
  if FConn <> nil then
  begin
    try
      if FConn.Connected then
        FConn.Close;
    except
    end;
    FConn.Free;
  end;
  FTx.Free;
  FLock.Free;
  inherited Destroy;
end;

procedure TDFeStore.Open;
var
  ErrMsg: PAnsiChar;
  RC: Integer;
begin
  try
    FConn.Open;
  except
    { Distributions ship the runtime library (libsqlite3.so.0) without the
      development symlink (libsqlite3.so). Retry once with the soname. }
    on E: EInOutError do
    begin
      {$IFDEF LINUX}
      if SQLiteDefaultLibrary = 'libsqlite3.so.0' then
        raise;
      SQLiteDefaultLibrary := 'libsqlite3.so.0';
      FConn.Open;
      {$ELSE}
      raise;
      {$ENDIF}
    end;
  end;

  { PRAGMAs are best-effort and must run outside a transaction: SQLDb's
    ExecuteDirect starts one implicitly, which rejects journal_mode=WAL, so we
    use the raw handle. }
  ErrMsg := nil;
  RC := sqlite3_exec(psqlite3(FConn.Handle),
    'PRAGMA journal_mode=WAL; ' +
    'PRAGMA synchronous=NORMAL; ' +
    'PRAGMA foreign_keys=ON; ' +
    'PRAGMA busy_timeout=5000;', nil, nil, @ErrMsg);
  if RC <> SQLITE_OK then
  begin
    if ErrMsg <> nil then
    begin
      LogWarn('could not apply sqlite pragmas', QuotedStr(string(ErrMsg)));
      sqlite3_free(ErrMsg);
    end
    else
      LogWarn('could not apply sqlite pragmas', IntToStr(RC));
  end;
end;

procedure TDFeStore.Migrate;
const
  SQL_SCHEMA =
    'CREATE TABLE IF NOT EXISTS documents (' +
    '  id INTEGER PRIMARY KEY AUTOINCREMENT,' +
    '  kind TEXT NOT NULL,' +
    '  chave TEXT NOT NULL,' +
    '  numero TEXT,' +
    '  serie TEXT,' +
    '  cnpj TEXT,' +
    '  status TEXT NOT NULL,' +
    '  cstat INTEGER DEFAULT 0,' +
    '  xmotivo TEXT,' +
    '  protocolo TEXT,' +
    '  codigo_verificacao TEXT,' +
    '  link TEXT,' +
    '  ambiente TEXT,' +
    '  backend TEXT,' +
    '  request_id TEXT,' +
    '  idempotency_key TEXT,' +
    '  payload_hash TEXT,' +
    '  xml_sent TEXT,' +
    '  xml_result TEXT,' +
    '  created_at TEXT NOT NULL,' +
    '  updated_at TEXT NOT NULL' +
    ');' +
    'CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_kind_chave ' +
    '  ON documents(kind, chave);' +
    'CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_idem ' +
    '  ON documents(kind, idempotency_key) WHERE idempotency_key IS NOT NULL;' +
    'CREATE INDEX IF NOT EXISTS ix_documents_created ON documents(created_at);' +
    'CREATE TABLE IF NOT EXISTS events (' +
    '  id INTEGER PRIMARY KEY AUTOINCREMENT,' +
    '  document_id INTEGER NOT NULL,' +
    '  event_type TEXT NOT NULL,' +
    '  cstat INTEGER,' +
    '  xmotivo TEXT,' +
    '  protocolo TEXT,' +
    '  xml TEXT,' +
    '  request_id TEXT,' +
    '  created_at TEXT NOT NULL,' +
    '  FOREIGN KEY(document_id) REFERENCES documents(id) ON DELETE CASCADE' +
    ');' +
    'CREATE INDEX IF NOT EXISTS ix_events_document ON events(document_id);';
var
  Parts: TStringList;
  I: Integer;
begin
  FLock.Enter;
  try
    Parts := TStringList.Create;
    try
      Parts.Delimiter := ';';
      Parts.StrictDelimiter := True;
      Parts.DelimitedText := SQL_SCHEMA;
      StartTx;
      try
        for I := 0 to Parts.Count - 1 do
          if Trim(Parts[I]) <> '' then
            FConn.ExecuteDirect(Trim(Parts[I]));
        CommitTx;
      except
        RollbackTx;
        raise;
      end;
    finally
      Parts.Free;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.NewQuery(const ASQL: string): TSQLQuery;
begin
  Result := TSQLQuery.Create(nil);
  Result.Database := FConn;
  Result.Transaction := FTx;
  Result.SQL.Text := ASQL;
end;

procedure TDFeStore.StartTx;
begin
  if not FTx.Active then
    FTx.StartTransaction;
end;

procedure TDFeStore.CommitTx;
begin
  if FTx.Active then
    FTx.Commit;
end;

procedure TDFeStore.RollbackTx;
begin
  if FTx.Active then
    FTx.Rollback;
end;

function TDFeStore.RowToDocument(Q: TSQLQuery): TDocument;
begin
  Result.Id := 0;
  Result.Kind := dkNFe;
  Result.Status := dsError;
  Result.CStat := 0;
  Result.Chave := '';
  Result.Numero := '';
  Result.Serie := '';
  Result.Cnpj := '';
  Result.XMotivo := '';
  Result.Protocolo := '';
  Result.CodigoVerificacao := '';
  Result.Link := '';
  Result.Ambiente := '';
  Result.Backend := '';
  Result.RequestId := '';
  Result.IdempotencyKey := '';
  Result.PayloadHash := '';
  Result.CreatedAt := '';
  Result.UpdatedAt := '';
  Result.Id := StrToInt64Def(Q.FieldByName('id').AsString, 0);
  if SameText(Q.FieldByName('kind').AsString, 'nfse') then
    Result.Kind := dkNFSe
  else
    Result.Kind := dkNFe;
  Result.Chave := Q.FieldByName('chave').AsString;
  Result.Numero := Q.FieldByName('numero').AsString;
  Result.Serie := Q.FieldByName('serie').AsString;
  Result.Cnpj := Q.FieldByName('cnpj').AsString;
  Result.Status := StrToDocStatus(Q.FieldByName('status').AsString, dsError);
  Result.CStat := StrToIntDef(Q.FieldByName('cstat').AsString, 0);
  Result.XMotivo := Q.FieldByName('xmotivo').AsString;
  Result.Protocolo := Q.FieldByName('protocolo').AsString;
  Result.CodigoVerificacao := Q.FieldByName('codigo_verificacao').AsString;
  Result.Link := Q.FieldByName('link').AsString;
  Result.Ambiente := Q.FieldByName('ambiente').AsString;
  Result.Backend := Q.FieldByName('backend').AsString;
  Result.RequestId := Q.FieldByName('request_id').AsString;
  Result.IdempotencyKey := Q.FieldByName('idempotency_key').AsString;
  Result.PayloadHash := Q.FieldByName('payload_hash').AsString;
  Result.CreatedAt := Q.FieldByName('created_at').AsString;
  Result.UpdatedAt := Q.FieldByName('updated_at').AsString;
end;

function TDFeStore.Ping: Boolean;
var
  Q: TSQLQuery;
begin
  Result := False;
  FLock.Enter;
  try
    try
      StartTx;
      Q := NewQuery('SELECT 1 AS ok');
      try
        Q.Open;
        Result := not Q.EOF;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      on E: Exception do
      begin
        RollbackTx;
        LogException('storage ping failed', E);
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.InsertDocument(const ADoc: TDocument; const AXmlSent,
  APayloadHash, AIdempotencyKey: string): Int64;
var
  Q: TSQLQuery;
  Now: string;
begin
  Now := NowIso;
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'INSERT INTO documents (kind, chave, numero, serie, cnpj, status, cstat, ' +
        'xmotivo, protocolo, codigo_verificacao, link, ambiente, backend, ' +
        'request_id, idempotency_key, payload_hash, xml_sent, xml_result, ' +
        'created_at, updated_at) VALUES (:kind, :chave, :numero, :serie, :cnpj, ' +
        ':status, :cstat, :xmotivo, :protocolo, :codigo_verificacao, :link, ' +
        ':ambiente, :backend, :request_id, :idempotency_key, :payload_hash, ' +
        ':xml_sent, :xml_result, :created_at, :updated_at)');
      try
        Q.ParamByName('kind').AsString := DFeKindToStr(ADoc.Kind);
        Q.ParamByName('chave').AsString := ADoc.Chave;
        Q.ParamByName('numero').AsString := ADoc.Numero;
        Q.ParamByName('serie').AsString := ADoc.Serie;
        Q.ParamByName('cnpj').AsString := ADoc.Cnpj;
        Q.ParamByName('status').AsString := DocStatusToStr(ADoc.Status);
        Q.ParamByName('cstat').AsInteger := ADoc.CStat;
        Q.ParamByName('xmotivo').AsString := ADoc.XMotivo;
        Q.ParamByName('protocolo').AsString := ADoc.Protocolo;
        Q.ParamByName('codigo_verificacao').AsString := ADoc.CodigoVerificacao;
        Q.ParamByName('link').AsString := ADoc.Link;
        Q.ParamByName('ambiente').AsString := ADoc.Ambiente;
        Q.ParamByName('backend').AsString := ADoc.Backend;
        Q.ParamByName('request_id').AsString := ADoc.RequestId;
        if AIdempotencyKey = '' then
          Q.ParamByName('idempotency_key').Clear
        else
          Q.ParamByName('idempotency_key').AsString := AIdempotencyKey;
        Q.ParamByName('payload_hash').AsString := APayloadHash;
        Q.ParamByName('xml_sent').AsString := AXmlSent;
        Q.ParamByName('xml_result').AsString := '';
        Q.ParamByName('created_at').AsString := Now;
        Q.ParamByName('updated_at').AsString := Now;
        Q.ExecSQL;
      finally
        Q.Free;
      end;

      Q := NewQuery('SELECT last_insert_rowid() AS id');
      try
        Q.Open;
        Result := StrToInt64Def(Q.FieldByName('id').AsString, 0);
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

procedure TDFeStore.ResetForRetry(const AId: Int64; const AXmlSent,
  APayloadHash, AIdempotencyKey, ARequestId: string);
var
  Q: TSQLQuery;
begin
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'UPDATE documents SET status=:status, cstat=0, xmotivo='''', ' +
        'protocolo='''', codigo_verificacao='''', link='''', xml_sent=:xml_sent, ' +
        'xml_result='''', request_id=:request_id, payload_hash=:payload_hash, ' +
        'idempotency_key=COALESCE(NULLIF(:idem, ''''), idempotency_key), ' +
        'updated_at=:updated_at WHERE id=:id');
      try
        Q.ParamByName('status').AsString := DocStatusToStr(dsProcessing);
        Q.ParamByName('xml_sent').AsString := AXmlSent;
        Q.ParamByName('request_id').AsString := ARequestId;
        Q.ParamByName('payload_hash').AsString := APayloadHash;
        Q.ParamByName('idem').AsString := AIdempotencyKey;
        Q.ParamByName('updated_at').AsString := NowIso;
        Q.ParamByName('id').AsLargeInt := AId;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

procedure TDFeStore.FinishDocument(const AId: Int64; const AStatus: TDocStatus;
  const ACStat: Integer; const AXMotivo, AProtocolo, ACodigoVerificacao,
  ALink, AXmlResult, ABackend: string);
var
  Q: TSQLQuery;
begin
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'UPDATE documents SET status=:status, cstat=:cstat, xmotivo=:xmotivo, ' +
        'protocolo=:protocolo, codigo_verificacao=:codigo_verificacao, ' +
        'link=:link, xml_result=:xml_result, backend=:backend, updated_at=:updated_at ' +
        'WHERE id=:id');
      try
        Q.ParamByName('status').AsString := DocStatusToStr(AStatus);
        Q.ParamByName('cstat').AsInteger := ACStat;
        Q.ParamByName('xmotivo').AsString := AXMotivo;
        Q.ParamByName('protocolo').AsString := AProtocolo;
        Q.ParamByName('codigo_verificacao').AsString := ACodigoVerificacao;
        Q.ParamByName('link').AsString := ALink;
        Q.ParamByName('xml_result').AsString := AXmlResult;
        Q.ParamByName('backend').AsString := ABackend;
        Q.ParamByName('updated_at').AsString := NowIso;
        Q.ParamByName('id').AsLargeInt := AId;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

procedure TDFeStore.MarkError(const AId: Int64; const AMessage: string);
var
  Q: TSQLQuery;
begin
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'UPDATE documents SET status=:status, xmotivo=:xmotivo, ' +
        'updated_at=:updated_at WHERE id=:id');
      try
        Q.ParamByName('status').AsString := DocStatusToStr(dsError);
        Q.ParamByName('xmotivo').AsString := AMessage;
        Q.ParamByName('updated_at').AsString := NowIso;
        Q.ParamByName('id').AsLargeInt := AId;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

procedure TDFeStore.AddEvent(const ADocumentId: Int64; const AEventType: string;
  const ACStat: Integer; const AXMotivo, AProtocolo, AXml, ARequestId: string);
var
  Q: TSQLQuery;
begin
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'INSERT INTO events (document_id, event_type, cstat, xmotivo, protocolo, ' +
        'xml, request_id, created_at) VALUES (:document_id, :event_type, :cstat, ' +
        ':xmotivo, :protocolo, :xml, :request_id, :created_at)');
      try
        Q.ParamByName('document_id').AsLargeInt := ADocumentId;
        Q.ParamByName('event_type').AsString := AEventType;
        Q.ParamByName('cstat').AsInteger := ACStat;
        Q.ParamByName('xmotivo').AsString := AXMotivo;
        Q.ParamByName('protocolo').AsString := AProtocolo;
        Q.ParamByName('xml').AsString := AXml;
        Q.ParamByName('request_id').AsString := ARequestId;
        Q.ParamByName('created_at').AsString := NowIso;
        Q.ExecSQL;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.FindByChave(const AKind: TDFeKind; const AChave: string): TDocument;
var
  Q: TSQLQuery;
begin
  Result.Id := 0;
  Result.Kind := AKind;
  Result.Status := dsError;
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery('SELECT * FROM documents WHERE kind=:kind AND chave=:chave LIMIT 1');
      try
        Q.ParamByName('kind').AsString := DFeKindToStr(AKind);
        Q.ParamByName('chave').AsString := AChave;
        Q.Open;
        if not Q.EOF then
          Result := RowToDocument(Q);
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.FindByIdempotency(const AKind: TDFeKind; const AKey: string): TDocument;
var
  Q: TSQLQuery;
begin
  Result.Id := 0;
  Result.Kind := AKind;
  Result.Status := dsError;
  if AKey = '' then Exit;
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'SELECT * FROM documents WHERE kind=:kind AND idempotency_key=:key LIMIT 1');
      try
        Q.ParamByName('kind').AsString := DFeKindToStr(AKind);
        Q.ParamByName('key').AsString := AKey;
        Q.Open;
        if not Q.EOF then
          Result := RowToDocument(Q);
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.FindById(const AId: Int64): TDocument;
var
  Q: TSQLQuery;
begin
  Result.Id := 0;
  Result.Kind := dkNFe;
  Result.Status := dsError;
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery('SELECT * FROM documents WHERE id=:id LIMIT 1');
      try
        Q.ParamByName('id').AsLargeInt := AId;
        Q.Open;
        if not Q.EOF then
          Result := RowToDocument(Q);
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.ListDocuments(const AKind, AStatus: string;
  const ALimit, AOffset: Integer): TDocumentArray;
var
  Q: TSQLQuery;
  N: Integer;
begin
  Result := nil;
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery(
        'SELECT * FROM documents WHERE (:kind = '''' OR kind = :kind) AND ' +
        '(:status = '''' OR status = :status) ORDER BY id DESC ' +
        'LIMIT :lim OFFSET :off');
      try
        Q.ParamByName('kind').AsString := AKind;
        Q.ParamByName('status').AsString := AStatus;
        Q.ParamByName('lim').AsInteger := ALimit;
        Q.ParamByName('off').AsInteger := AOffset;
        Q.Open;
        N := 0;
        while not Q.EOF do
        begin
          SetLength(Result, N + 1);
          Result[N] := RowToDocument(Q);
          Inc(N);
          Q.Next;
        end;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.GetXmlSent(const AId: Int64): string;
var
  Q: TSQLQuery;
begin
  Result := '';
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery('SELECT xml_sent FROM documents WHERE id=:id');
      try
        Q.ParamByName('id').AsLargeInt := AId;
        Q.Open;
        if not Q.EOF then
          Result := Q.FieldByName('xml_sent').AsString;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.GetXmlResult(const AId: Int64): string;
var
  Q: TSQLQuery;
begin
  Result := '';
  FLock.Enter;
  try
    StartTx;
    try
      Q := NewQuery('SELECT xml_result FROM documents WHERE id=:id');
      try
        Q.ParamByName('id').AsLargeInt := AId;
        Q.Open;
        if not Q.EOF then
          Result := Q.FieldByName('xml_result').AsString;
      finally
        Q.Free;
      end;
      CommitTx;
    except
      RollbackTx;
      raise;
    end;
  finally
    FLock.Leave;
  end;
end;

function TDFeStore.EventsAsJson(const AId: Int64): string;
var
  Q: TSQLQuery;
  Arr: TJSONArray;
  O: TJSONObject;
begin
  Arr := TJSONArray.Create;
  try
    FLock.Enter;
    try
      StartTx;
      try
        Q := NewQuery(
          'SELECT event_type, cstat, xmotivo, protocolo, created_at ' +
          'FROM events WHERE document_id=:id ORDER BY id');
        try
          Q.ParamByName('id').AsLargeInt := AId;
          Q.Open;
          while not Q.EOF do
          begin
            O := TJSONObject.Create;
            O.Add('type', Q.FieldByName('event_type').AsString);
            O.Add('cstat', StrToIntDef(Q.FieldByName('cstat').AsString, 0));
            O.Add('xmotivo', Q.FieldByName('xmotivo').AsString);
            O.Add('protocolo', Q.FieldByName('protocolo').AsString);
            O.Add('created_at', Q.FieldByName('created_at').AsString);
            Arr.Add(O);
            Q.Next;
          end;
        finally
          Q.Free;
        end;
        CommitTx;
      except
        RollbackTx;
        raise;
      end;
    finally
      FLock.Leave;
    end;
    Result := Arr.AsJSON;
  finally
    Arr.Free;
  end;
end;

function TDFeStore.StatsAsJson: string;
const
  STATUS_NAMES: array[0..4] of string =
    ('processing', 'authorized', 'rejected', 'cancelled', 'error');
var
  Q: TSQLQuery;
  O, ByKind, ByStatus, KindObj, NFeObj, NFSeObj: TJSONObject;
  I, N, Total: Integer;
  Kind, St: string;

  function NewCounter: TJSONObject;
  var
    J: Integer;
  begin
    Result := TJSONObject.Create;
    Result.Add('total', 0);
    for J := Low(STATUS_NAMES) to High(STATUS_NAMES) do
      Result.Add(STATUS_NAMES[J], 0);
  end;

  procedure Bump(const AObj: TJSONObject; const AName: string;
    const AValue: Integer);
  begin
    if AObj.IndexOfName(AName) < 0 then
      AObj.Add(AName, 0);
    AObj.Integers[AName] := AObj.Integers[AName] + AValue;
  end;

begin
  O := TJSONObject.Create;
  try
    NFeObj := NewCounter;
    NFSeObj := NewCounter;
    ByKind := TJSONObject.Create;
    ByStatus := TJSONObject.Create;
    try
      ByKind.Add('nfe', 0);
      ByKind.Add('nfse', 0);
      for I := Low(STATUS_NAMES) to High(STATUS_NAMES) do
        ByStatus.Add(STATUS_NAMES[I], 0);

      Total := 0;
      FLock.Enter;
      try
        StartTx;
        try
          Q := NewQuery(
            'SELECT kind, status, COUNT(*) AS total FROM documents ' +
            'GROUP BY kind, status');
          try
            Q.Open;
            while not Q.EOF do
            begin
              Kind := LowerCase(Q.FieldByName('kind').AsString);
              St := LowerCase(Q.FieldByName('status').AsString);
              N := Q.FieldByName('total').AsInteger;
              Inc(Total, N);

              Bump(ByStatus, St, N);
              if Kind = 'nfe' then
                KindObj := NFeObj
              else if Kind = 'nfse' then
                KindObj := NFSeObj
              else
                KindObj := nil;
              if KindObj <> nil then
              begin
                Bump(KindObj, St, N);
                Bump(KindObj, 'total', N);
                Bump(ByKind, Kind, N);
              end;
              Q.Next;
            end;
          finally
            Q.Free;
          end;
          CommitTx;
        except
          RollbackTx;
          raise;
        end;
      finally
        FLock.Leave;
      end;

      O.Add('total', Total);
      O.Add('byKind', ByKind);
      ByKind := nil;
      O.Add('byStatus', ByStatus);
      ByStatus := nil;
      O.Add('nfe', NFeObj);
      NFeObj := nil;
      O.Add('nfse', NFSeObj);
      NFSeObj := nil;
      Result := O.AsJSON;
    finally
      ByKind.Free;
      ByStatus.Free;
      NFeObj.Free;
      NFSeObj.Free;
    end;
  finally
    O.Free;
  end;
end;

end.
