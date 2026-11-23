{ The local database of a company (docs/12 §7): one SQLite file, in WAL (the sync thread writes
  while the screens read), with the schema migrated when it opens. Each thread opens its own
  TLocalDb on the same file. }
unit uDb;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, sqldb, sqlite3conn;

type
  TLocalDb = class
  private
    FConnection: TSQLite3Connection;
    FTransaction: TSQLTransaction;
    procedure Pragma(const Sql: string);
    procedure Migrate;
  public
    constructor Create(const FileName: string);
    destructor Destroy; override;
    { A query on this connection (the caller frees it). }
    function Query(const Sql: string): TSQLQuery;
    { Runs a statement with its parameters (name → value) and commits. }
    procedure Execute(const Sql: string; const Params: array of const);
    function Meta(const Key: string; const Default: string = ''): string;
    procedure SetMeta(const Key, Value: string);
    procedure DeleteMeta(const Key: string);
    function SchemaVersion: Integer;
    procedure Commit;
    property Connection: TSQLite3Connection read FConnection;
  end;

implementation

uses
  db, sqlite3dyn, uSchema;

constructor TLocalDb.Create(const FileName: string);
begin
  inherited Create;
  FConnection := TSQLite3Connection.Create(nil);
  FTransaction := TSQLTransaction.Create(nil);
  FConnection.DatabaseName := FileName;
  FConnection.Transaction := FTransaction;
  FConnection.Open;
  // Outside any transaction (SQLdb opens one only with the first statement)
  Pragma('PRAGMA journal_mode = WAL');
  Pragma('PRAGMA synchronous = NORMAL');
  Pragma('PRAGMA foreign_keys = ON');
  Pragma('PRAGMA busy_timeout = 5000');
  Migrate;
end;

destructor TLocalDb.Destroy;
begin
  if Assigned(FTransaction) and FTransaction.Active then
    FTransaction.Rollback;
  FConnection.Free;
  FTransaction.Free;
  inherited Destroy;
end;

procedure TLocalDb.Pragma(const Sql: string);
var
  Error: PChar;
begin
  Error := nil;
  if sqlite3_exec(FConnection.Handle, PChar(Sql), nil, nil, @Error) <> SQLITE_OK then
  begin
    try
      raise Exception.CreateFmt('SQLite: %s (%s)', [string(Error), Sql]);
    finally
      sqlite3_free(Error);
    end;
  end;
end;

procedure TLocalDb.Migrate;
var
  Version, I: Integer;
begin
  Pragma('CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)');
  Version := SchemaVersion;
  if Version > High(Migrations) + 1 then
    raise Exception.CreateFmt('O banco local é de uma versão mais nova do app (%d).', [Version]);
  for I := Version to High(Migrations) do
  begin
    // Each migration and its version number in one transaction
    Pragma('BEGIN IMMEDIATE');
    try
      Pragma(Migrations[I]);
      Pragma(Format('INSERT INTO meta (key, value) VALUES (''schema_version'', ''%d'') ' +
        'ON CONFLICT (key) DO UPDATE SET value = excluded.value', [I + 1]));
      Pragma('COMMIT');
    except
      Pragma('ROLLBACK');
      raise;
    end;
  end;
end;

function TLocalDb.Query(const Sql: string): TSQLQuery;
begin
  Result := TSQLQuery.Create(nil);
  Result.Database := FConnection;
  Result.Transaction := FTransaction;
  Result.SQL.Text := Sql;
end;

function TextOf(const V: TVarRec): string;
begin
  case V.VType of
    vtAnsiString: Result := AnsiString(V.VAnsiString);
    vtUnicodeString: Result := UTF8Encode(UnicodeString(V.VUnicodeString));
    vtChar: Result := V.VChar;
    vtWideChar: Result := UTF8Encode(UnicodeString(V.VWideChar));
    vtPChar: Result := V.VPChar;
  else
    raise Exception.Create('Execute: o nome do parâmetro é texto.');
  end;
end;

procedure TLocalDb.Execute(const Sql: string; const Params: array of const);
var
  Q: TSQLQuery;
  Param: TParam;
  I: Integer;
begin
  Q := Query(Sql);
  try
    if Length(Params) mod 2 <> 0 then
      raise Exception.Create('Execute: os parâmetros vão aos pares (nome, valor).');
    I := 0;
    while I < Length(Params) do
    begin
      Param := Q.ParamByName(TextOf(Params[I]));
      with Params[I + 1] do
        case VType of
          vtAnsiString, vtUnicodeString, vtChar, vtWideChar, vtPChar: Param.AsString := TextOf(Params[I + 1]);
          vtInteger: Param.AsInteger := VInteger;
          vtInt64: Param.AsLargeInt := VInt64^;
          vtBoolean: Param.AsBoolean := VBoolean;
        else
          raise Exception.Create('Execute: tipo de parâmetro não suportado.');
        end;
      Inc(I, 2);
    end;
    Q.ExecSQL;
    FTransaction.Commit;
  finally
    Q.Free;
  end;
end;

function TLocalDb.Meta(const Key: string; const Default: string): string;
var
  Q: TSQLQuery;
begin
  Q := Query('SELECT value FROM meta WHERE key = :key');
  try
    Q.ParamByName('key').AsString := Key;
    Q.Open;
    if Q.EOF then
      Result := Default
    else
      Result := Q.Fields[0].AsString;
    Q.Close;
    // A read ends its transaction: in WAL, an open one would keep seeing an old snapshot
    FTransaction.Commit;
  finally
    Q.Free;
  end;
end;

procedure TLocalDb.SetMeta(const Key, Value: string);
begin
  Execute('INSERT INTO meta (key, value) VALUES (:key, :value) ON CONFLICT (key) DO UPDATE SET value = excluded.value',
    ['key', Key, 'value', Value]);
end;

procedure TLocalDb.DeleteMeta(const Key: string);
begin
  Execute('DELETE FROM meta WHERE key = :key', ['key', Key]);
end;

function TLocalDb.SchemaVersion: Integer;
begin
  Result := StrToIntDef(Meta('schema_version', '0'), 0);
end;

procedure TLocalDb.Commit;
begin
  if FTransaction.Active then
    FTransaction.Commit;
end;

end.
