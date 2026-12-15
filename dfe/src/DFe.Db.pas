{ SQLite: uma conexão, serializada por uma seção crítica recursiva (o SQLite
  em WAL dá conta do volume de uma API fiscal), e as migrações do schema. }
unit DFe.Db;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, sqlite3;

type
  EDbError = class(Exception);

  TDb = class
  private
    FDb: psqlite3;
    FLock: TRTLCriticalSection;
    FTxDepth: Integer;
    function Prepare(const SQL: string; const Params: array of const): psqlite3_stmt;
    procedure Check(Rc: Integer; const Ctx: string);
    function RowToJSON(Stmt: psqlite3_stmt): TJSONObject;
  public
    constructor Create(const FileName: string);
    destructor Destroy; override;
    procedure Lock;
    procedure Unlock;
    { Transação: trava a conexão até o Commit/Rollback (aninhadas viram uma só) }
    procedure BeginTx;
    procedure Commit;
    procedure Rollback;
    function Exec(const SQL: string; const Params: array of const): Integer;
    procedure ExecScript(const SQL: string);
    function Query(const SQL: string; const Params: array of const): TJSONArray;
    function QueryOne(const SQL: string; const Params: array of const): TJSONObject;
    function QueryValue(const SQL: string; const Params: array of const; const Def: string = ''): string;
    function QueryInt(const SQL: string; const Params: array of const; Def: Int64 = 0): Int64;
    function LastInsertId: Int64;
    procedure Migrate;
  end;

var
  Db: TDb;

implementation

uses
  ctypes, DFe.Log;

const
  Migrations: array[1..2] of string = (
    // 1: schema inicial
    'CREATE TABLE clients ('#10 +
    '  client_id TEXT PRIMARY KEY,'#10 +
    '  secret_hash TEXT NOT NULL,'#10 +
    '  name TEXT,'#10 +
    '  scopes TEXT NOT NULL DEFAULT ''empresa nfe nfse conta'','#10 +
    '  active INTEGER NOT NULL DEFAULT 1,'#10 +
    '  created_at TEXT NOT NULL,'#10 +
    '  updated_at TEXT NOT NULL);'#10 +
    'CREATE TABLE tokens ('#10 +
    '  token_hash TEXT PRIMARY KEY,'#10 +
    '  client_id TEXT NOT NULL REFERENCES clients(client_id) ON DELETE CASCADE,'#10 +
    '  scopes TEXT NOT NULL,'#10 +
    '  expires_at INTEGER NOT NULL,'#10 +
    '  created_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_tokens_expires ON tokens(expires_at);'#10 +

    'CREATE TABLE empresas ('#10 +
    '  cpf_cnpj TEXT PRIMARY KEY,'#10 +
    '  data TEXT NOT NULL,'#10 +                // o JSON da empresa (Empresa)
    '  nome_razao_social TEXT,'#10 +
    '  created_at TEXT NOT NULL,'#10 +
    '  updated_at TEXT NOT NULL);'#10 +
    'CREATE TABLE empresa_configs ('#10 +
    '  cpf_cnpj TEXT NOT NULL REFERENCES empresas(cpf_cnpj) ON DELETE CASCADE,'#10 +
    '  tipo TEXT NOT NULL,'#10 +                // nfe | nfse | nfce ...
    '  data TEXT NOT NULL,'#10 +                // JSON da configuração (segredos selados)
    '  updated_at TEXT NOT NULL,'#10 +
    '  PRIMARY KEY (cpf_cnpj, tipo));'#10 +
    'CREATE TABLE certificados ('#10 +
    '  cpf_cnpj TEXT PRIMARY KEY REFERENCES empresas(cpf_cnpj) ON DELETE CASCADE,'#10 +
    '  id TEXT NOT NULL,'#10 +
    '  pfx_sealed TEXT NOT NULL,'#10 +
    '  senha_sealed TEXT NOT NULL,'#10 +
    '  serial_number TEXT, issuer_name TEXT, subject_name TEXT,'#10 +
    '  not_valid_before TEXT, not_valid_after TEXT, thumbprint TEXT,'#10 +
    '  cert_cpf_cnpj TEXT, nome_razao_social TEXT,'#10 +
    '  created_at TEXT NOT NULL);'#10 +
    'CREATE TABLE logotipos ('#10 +
    '  cpf_cnpj TEXT PRIMARY KEY REFERENCES empresas(cpf_cnpj) ON DELETE CASCADE,'#10 +
    '  content_type TEXT NOT NULL,'#10 +
    '  data_b64 TEXT NOT NULL,'#10 +
    '  updated_at TEXT NOT NULL);'#10 +

    // NF-e (modelo 55)
    'CREATE TABLE nfe ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  ambiente TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +
    '  referencia TEXT,'#10 +
    '  modelo INTEGER NOT NULL DEFAULT 55,'#10 +
    '  serie INTEGER, numero INTEGER, tipo_emissao INTEGER,'#10 +
    '  chave TEXT, data_emissao TEXT, valor_total REAL,'#10 +
    '  lote_id TEXT,'#10 +
    '  request TEXT NOT NULL,'#10 +            // o pedido de emissão (JSON)
    '  xml_nota TEXT,'#10 +                    // a NFe assinada
    '  xml_protocolo TEXT,'#10 +               // o protNFe
    '  autorizacao TEXT,'#10 +                 // DfeAutorizacao (JSON)
    '  dest_email TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE UNIQUE INDEX ux_nfe_referencia ON nfe(cpf_cnpj, referencia) WHERE referencia IS NOT NULL;'#10 +
    'CREATE INDEX ix_nfe_chave ON nfe(chave);'#10 +
    'CREATE INDEX ix_nfe_cpf_cnpj ON nfe(cpf_cnpj, created_at);'#10 +

    // Eventos da NF-e: cancelamento, carta de correção, inutilização e os demais
    'CREATE TABLE nfe_eventos ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  nfe_id TEXT,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  categoria TEXT NOT NULL,'#10 +          // cancelamento | carta-correcao | inutilizacao | evento
    '  tipo_evento TEXT,'#10 +
    '  ambiente TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +
    '  chave_acesso TEXT,'#10 +
    '  numero_sequencial INTEGER,'#10 +
    '  data_evento TEXT, data_recebimento TEXT,'#10 +
    '  codigo_status INTEGER, motivo_status TEXT, numero_protocolo TEXT,'#10 +
    '  codigo_mensagem INTEGER, mensagem TEXT,'#10 +
    '  dados TEXT NOT NULL,'#10 +              // o pedido (JSON)
    '  xml TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_nfe_eventos_nfe ON nfe_eventos(nfe_id, categoria);'#10 +

    'CREATE TABLE lotes ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  tipo TEXT NOT NULL,'#10 +               // nfe | nfse
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  ambiente TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +
    '  referencia TEXT,'#10 +
    '  id_lote TEXT,'#10 +
    '  recibo TEXT,'#10 +                      // JSON
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_lotes ON lotes(tipo, cpf_cnpj, created_at);'#10 +

    // NFS-e (DPS)
    'CREATE TABLE nfse ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  ambiente TEXT NOT NULL,'#10 +
    '  provedor TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +
    '  referencia TEXT,'#10 +
    '  numero TEXT, codigo_verificacao TEXT, link_url TEXT, data_emissao TEXT,'#10 +
    '  chave TEXT, serie_dps TEXT, numero_dps TEXT, protocolo TEXT,'#10 +
    '  lote_id TEXT,'#10 +
    '  request TEXT NOT NULL,'#10 +
    '  xml_dps TEXT, xml_nfse TEXT,'#10 +
    '  mensagens TEXT,'#10 +
    '  cancelamento TEXT,'#10 +                // NfseCancelamento (JSON)
    '  xml_cancelamento TEXT,'#10 +
    '  toma_email TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE UNIQUE INDEX ux_nfse_referencia ON nfse(cpf_cnpj, referencia) WHERE referencia IS NOT NULL;'#10 +
    'CREATE INDEX ix_nfse_cpf_cnpj ON nfse(cpf_cnpj, created_at);'#10 +

    'CREATE TABLE emails ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  documento TEXT NOT NULL,'#10 +          // nfe/<id> | nfse/<id>
    '  destinatarios TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +
    '  status_message TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +

    // Fila de trabalho (emissões e eventos) processada pelos workers
    'CREATE TABLE jobs ('#10 +
    '  id INTEGER PRIMARY KEY AUTOINCREMENT,'#10 +
    '  kind TEXT NOT NULL,'#10 +
    '  target_id TEXT NOT NULL,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL DEFAULT ''queued'','#10 + // queued | running | done | failed
    '  attempts INTEGER NOT NULL DEFAULT 0,'#10 +
    '  run_after INTEGER NOT NULL DEFAULT 0,'#10 +
    '  payload TEXT,'#10 +
    '  last_error TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_jobs_status ON jobs(status, run_after);'#10 +
    'CREATE INDEX ix_jobs_target ON jobs(target_id);'#10,

    // 2: boletos (cobrança registrada pelas APIs dos bancos)
    'CREATE TABLE contas_cobranca ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  nome TEXT,'#10 +
    '  banco TEXT NOT NULL,'#10 +              // código público (banco_do_brasil, itau...)
    '  ambiente TEXT NOT NULL,'#10 +
    '  ativa INTEGER NOT NULL DEFAULT 1,'#10 +
    '  data TEXT NOT NULL,'#10 +               // configuração (JSON) sem segredos
    '  segredos TEXT,'#10 +                    // JSON cifrado: client_secret, certificados
    '  nosso_numero_proximo INTEGER NOT NULL DEFAULT 1,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_contas_cobranca ON contas_cobranca(cpf_cnpj);'#10 +

    'CREATE TABLE boletos ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  cpf_cnpj TEXT NOT NULL,'#10 +
    '  conta_id TEXT NOT NULL,'#10 +
    '  ambiente TEXT NOT NULL,'#10 +
    '  status TEXT NOT NULL,'#10 +             // pendente registrado rejeitado erro liquidado baixado
    '  referencia TEXT,'#10 +
    '  nosso_numero TEXT, seu_numero TEXT, numero_documento TEXT,'#10 +
    '  vencimento TEXT NOT NULL, valor REAL NOT NULL,'#10 +
    '  linha_digitavel TEXT, codigo_barras TEXT, url TEXT,'#10 +
    '  pix_emv TEXT, pix_txid TEXT, pix_url TEXT,'#10 +
    '  situacao_banco TEXT, valor_pago REAL, data_pagamento TEXT, data_baixa TEXT,'#10 +
    '  titulo TEXT NOT NULL,'#10 +             // dados do título (JSON) usados em cada comando
    '  mensagens TEXT,'#10 +
    '  pagador_email TEXT,'#10 +
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE UNIQUE INDEX ux_boletos_referencia ON boletos(cpf_cnpj, referencia) WHERE referencia IS NOT NULL;'#10 +
    'CREATE UNIQUE INDEX ux_boletos_nosso_numero ON boletos(conta_id, nosso_numero) WHERE nosso_numero IS NOT NULL AND nosso_numero <> '''';'#10 +
    'CREATE INDEX ix_boletos_cpf_cnpj ON boletos(cpf_cnpj, created_at);'#10 +

    'CREATE TABLE boleto_comandos ('#10 +
    '  id TEXT PRIMARY KEY,'#10 +
    '  boleto_id TEXT,'#10 +                   // nulo na sincronização de conta
    '  conta_id TEXT NOT NULL,'#10 +
    '  tipo TEXT NOT NULL,'#10 +               // registro consulta baixa alteracao sincronizacao
    '  comando TEXT,'#10 +                     // na alteração: o que muda
    '  dados TEXT,'#10 +                       // pedido (JSON)
    '  status TEXT NOT NULL,'#10 +             // pendente concluido rejeitado erro
    '  mensagens TEXT,'#10 +
    '  resposta TEXT,'#10 +                    // resultado (JSON)
    '  created_at TEXT NOT NULL, updated_at TEXT NOT NULL);'#10 +
    'CREATE INDEX ix_boleto_comandos ON boleto_comandos(boleto_id, created_at);'
  );

{ TDb }

constructor TDb.Create(const FileName: string);
begin
  InitCriticalSection(FLock);
  Check(sqlite3_open_v2(PAnsiChar(AnsiString(FileName)), @FDb,
    SQLITE_OPEN_READWRITE or SQLITE_OPEN_CREATE or SQLITE_OPEN_FULLMUTEX, nil), 'open ' + FileName);
  sqlite3_busy_timeout(FDb, 10000);
  ExecScript('PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;');
end;

destructor TDb.Destroy;
begin
  if FDb <> nil then
    sqlite3_close(FDb);
  DoneCriticalSection(FLock);
  inherited Destroy;
end;

procedure TDb.Lock;
begin
  EnterCriticalSection(FLock);
end;

procedure TDb.Unlock;
begin
  LeaveCriticalSection(FLock);
end;

procedure TDb.Check(Rc: Integer; const Ctx: string);
begin
  if not (Rc in [SQLITE_OK, SQLITE_ROW, SQLITE_DONE]) then
    raise EDbError.CreateFmt('SQLite %s: %d %s', [Ctx, Rc, string(sqlite3_errmsg(FDb))]);
end;

procedure TDb.BeginTx;
begin
  Lock;
  if FTxDepth = 0 then
    try
      ExecScript('BEGIN IMMEDIATE');
    except
      Unlock;
      raise;
    end;
  Inc(FTxDepth);
end;

procedure TDb.Commit;
begin
  try
    Dec(FTxDepth);
    if FTxDepth = 0 then
      ExecScript('COMMIT');
  finally
    Unlock;
  end;
end;

procedure TDb.Rollback;
begin
  try
    Dec(FTxDepth);
    if FTxDepth = 0 then
      ExecScript('ROLLBACK');
  finally
    Unlock;
  end;
end;

function TDb.Prepare(const SQL: string; const Params: array of const): psqlite3_stmt;
var
  I, Rc: Integer;
  S: AnsiString;
begin
  Result := nil;
  Check(sqlite3_prepare_v2(FDb, PAnsiChar(AnsiString(SQL)), -1, @Result, nil), 'prepare: ' + Copy(SQL, 1, 80));
  try
    for I := 0 to High(Params) do
    begin
      case Params[I].VType of
        vtInteger: Rc := sqlite3_bind_int64(Result, I + 1, Params[I].VInteger);
        vtInt64: Rc := sqlite3_bind_int64(Result, I + 1, Params[I].VInt64^);
        vtQWord: Rc := sqlite3_bind_int64(Result, I + 1, Int64(Params[I].VQWord^));
        vtBoolean: Rc := sqlite3_bind_int(Result, I + 1, Ord(Params[I].VBoolean));
        vtExtended: Rc := sqlite3_bind_double(Result, I + 1, Params[I].VExtended^);
        vtCurrency: Rc := sqlite3_bind_double(Result, I + 1, Params[I].VCurrency^);
        vtPointer, vtObject, vtClass:
          Rc := sqlite3_bind_null(Result, I + 1);
        vtAnsiString, vtString, vtChar, vtUnicodeString, vtWideString, vtPChar:
          begin
            case Params[I].VType of
              vtAnsiString: S := AnsiString(Params[I].VAnsiString);
              vtString: S := Params[I].VString^;
              vtChar: S := Params[I].VChar;
              vtUnicodeString: S := UTF8Encode(UnicodeString(Params[I].VUnicodeString));
              vtWideString: S := UTF8Encode(WideString(Params[I].VWideString));
              vtPChar: S := AnsiString(Params[I].VPChar);
            end;
            Rc := sqlite3_bind_text(Result, I + 1, PAnsiChar(S), Length(S), sqlite3_destructor_type(SQLITE_TRANSIENT));
          end;
      else
        raise EDbError.CreateFmt('Tipo de parâmetro não suportado (%d) na posição %d', [Params[I].VType, I + 1]);
      end;
      Check(Rc, 'bind');
    end;
  except
    sqlite3_finalize(Result);
    raise;
  end;
end;

function TDb.RowToJSON(Stmt: psqlite3_stmt): TJSONObject;
var
  I, N: Integer;
  Name: string;
  P: PAnsiChar;
  S: AnsiString;
begin
  Result := TJSONObject.Create;
  N := sqlite3_column_count(Stmt);
  for I := 0 to N - 1 do
  begin
    Name := string(sqlite3_column_name(Stmt, I));
    case sqlite3_column_type(Stmt, I) of
      SQLITE_INTEGER: Result.Int64s[Name] := sqlite3_column_int64(Stmt, I);
      SQLITE_FLOAT: Result.Floats[Name] := sqlite3_column_double(Stmt, I);
      SQLITE_NULL: Result.Nulls[Name] := True;
    else
      P := PAnsiChar(sqlite3_column_text(Stmt, I));
      SetString(S, P, sqlite3_column_bytes(Stmt, I));
      Result.Strings[Name] := S;
    end;
  end;
end;

function TDb.Exec(const SQL: string; const Params: array of const): Integer;
var
  Stmt: psqlite3_stmt;
  Rc: Integer;
begin
  Lock;
  try
    Stmt := Prepare(SQL, Params);
    try
      repeat
        Rc := sqlite3_step(Stmt);
      until Rc <> SQLITE_ROW;
      Check(Rc, 'exec: ' + Copy(SQL, 1, 80));
      Result := sqlite3_changes(FDb);
    finally
      sqlite3_finalize(Stmt);
    end;
  finally
    Unlock;
  end;
end;

procedure TDb.ExecScript(const SQL: string);
var
  Err: PAnsiChar;
  Msg: string;
begin
  Lock;
  try
    Err := nil;
    if sqlite3_exec(FDb, PAnsiChar(AnsiString(SQL)), nil, nil, @Err) <> SQLITE_OK then
    begin
      Msg := string(Err);
      sqlite3_free(Err);
      raise EDbError.Create('SQLite: ' + Msg);
    end;
  finally
    Unlock;
  end;
end;

function TDb.Query(const SQL: string; const Params: array of const): TJSONArray;
var
  Stmt: psqlite3_stmt;
  Rc: Integer;
begin
  Result := TJSONArray.Create;
  Lock;
  try
    try
      Stmt := Prepare(SQL, Params);
      try
        repeat
          Rc := sqlite3_step(Stmt);
          if Rc = SQLITE_ROW then
            Result.Add(RowToJSON(Stmt));
        until Rc <> SQLITE_ROW;
        Check(Rc, 'query: ' + Copy(SQL, 1, 80));
      finally
        sqlite3_finalize(Stmt);
      end;
    except
      Result.Free;
      raise;
    end;
  finally
    Unlock;
  end;
end;

function TDb.QueryOne(const SQL: string; const Params: array of const): TJSONObject;
var
  A: TJSONArray;
begin
  Result := nil;
  A := Query(SQL, Params);
  try
    if A.Count > 0 then
      Result := TJSONObject(A.Extract(0));
  finally
    A.Free;
  end;
end;

function TDb.QueryValue(const SQL: string; const Params: array of const; const Def: string): string;
var
  O: TJSONObject;
begin
  Result := Def;
  O := QueryOne(SQL, Params);
  try
    if (O <> nil) and (O.Count > 0) and not O.Items[0].IsNull then
      Result := O.Items[0].AsString;
  finally
    O.Free;
  end;
end;

function TDb.QueryInt(const SQL: string; const Params: array of const; Def: Int64): Int64;
begin
  Result := StrToInt64Def(QueryValue(SQL, Params, ''), Def);
end;

function TDb.LastInsertId: Int64;
begin
  Result := sqlite3_last_insert_rowid(FDb);
end;

procedure TDb.Migrate;
var
  Version, I: Integer;
begin
  Version := QueryInt('PRAGMA user_version', []);
  for I := Version + 1 to High(Migrations) do
  begin
    BeginTx;
    try
      ExecScript(Migrations[I]);
      ExecScript('PRAGMA user_version = ' + IntToStr(I));
      Commit;
      LogInfo('migração aplicada', ['version', I]);
    except
      Rollback;
      raise;
    end;
  end;
end;

end.
