{ Fila de trabalho persistente (tabela jobs) e os workers que a processam.

  Toda operação que fala com a SEFAZ ou a prefeitura vira um job: a requisição
  grava o documento como pendente, enfileira e espera até DFE_SYNC_WAIT_MS pelo
  resultado (como a ACBr API, que responde "pendente" quando demora). Um job por
  empresa roda por vez (a numeração e os lotes da empresa não se cruzam). }
unit DFe.Jobs;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson;

type
  TJobProc = procedure(Job: TJSONObject);

  { Pede para tentar de novo mais tarde (falha de comunicação) }
  EJobRetry = class(Exception)
  public
    DelaySec: Integer;
    constructor Create(const Msg: string; ADelaySec: Integer);
  end;

procedure RegisterJobKind(const Kind: string; Proc: TJobProc; MaxAttempts: Integer = 8);
function EnqueueJob(const Kind, TargetId, CpfCnpj: string; const Payload: string = ''; DelaySec: Integer = 0): Int64;
{ Espera o job terminar (done/failed) até TimeoutMs; devolve o status final ou o atual }
function WaitJob(JobId: Int64; TimeoutMs: Integer): string;
function HasPendingJob(const TargetId: string): Boolean;
procedure StartWorkers(N: Integer);
procedure StopWorkers;

implementation

uses
  DateUtils, DFe.Db, DFe.Utils, DFe.Log, DFe.Auth;

type
  TKindEntry = record
    Kind: string;
    Proc: TJobProc;
    MaxAttempts: Integer;
  end;

  TJobWorker = class(TThread)
  private
    FIndex: Integer;
  protected
    procedure Execute; override;
  public
    constructor Create(AIndex: Integer);
  end;

var
  Kinds: array of TKindEntry;
  Workers: TList = nil;
  WakeEvent: PRTLEvent = nil;
  DoneEvent: PRTLEvent = nil;
  Stopping: Boolean = False;

constructor EJobRetry.Create(const Msg: string; ADelaySec: Integer);
begin
  inherited Create(Msg);
  DelaySec := ADelaySec;
end;

procedure RegisterJobKind(const Kind: string; Proc: TJobProc; MaxAttempts: Integer);
begin
  SetLength(Kinds, Length(Kinds) + 1);
  Kinds[High(Kinds)].Kind := Kind;
  Kinds[High(Kinds)].Proc := Proc;
  Kinds[High(Kinds)].MaxAttempts := MaxAttempts;
end;

function FindKind(const Kind: string; out E: TKindEntry): Boolean;
var
  I: Integer;
begin
  for I := 0 to High(Kinds) do
    if Kinds[I].Kind = Kind then
    begin
      E := Kinds[I];
      Exit(True);
    end;
  Result := False;
end;

function UnixNow: Int64;
begin
  Result := DateTimeToUnix(Now, False);
end;

function EnqueueJob(const Kind, TargetId, CpfCnpj: string; const Payload: string; DelaySec: Integer): Int64;
begin
  Db.Lock;
  try
    Db.Exec('INSERT INTO jobs (kind, target_id, cpf_cnpj, status, attempts, run_after, payload, created_at, updated_at) ' +
      'VALUES (?, ?, ?, ''queued'', 0, ?, ?, ?, ?)',
      [Kind, TargetId, CpfCnpj, UnixNow + DelaySec, Payload, NowISO, NowISO]);
    Result := Db.LastInsertId;
  finally
    Db.Unlock;
  end;
  if WakeEvent <> nil then
    RTLEventSetEvent(WakeEvent);
end;

function WaitJob(JobId: Int64; TimeoutMs: Integer): string;
var
  Deadline: QWord;
begin
  Deadline := GetTickCount64 + QWord(TimeoutMs);
  repeat
    Result := Db.QueryValue('SELECT status FROM jobs WHERE id = ?', [JobId], 'done');
    if (Result = 'done') or (Result = 'failed') then Exit;
    // um job reenfileirado para depois (retry) não vai terminar agora
    if (Result = 'queued') and (Db.QueryInt('SELECT run_after FROM jobs WHERE id = ?', [JobId]) > UnixNow + 1) then
      Exit;
    if DoneEvent <> nil then
      RTLEventWaitFor(DoneEvent, 200)
    else
      Sleep(200);
  until GetTickCount64 >= Deadline;
end;

function HasPendingJob(const TargetId: string): Boolean;
begin
  Result := Db.QueryInt('SELECT count(*) FROM jobs WHERE target_id = ? AND status IN (''queued'', ''running'')',
    [TargetId]) > 0;
end;

function ClaimJob: TJSONObject;
begin
  Result := nil;
  Db.BeginTx;
  try
    Result := Db.QueryOne(
      'SELECT * FROM jobs j WHERE j.status = ''queued'' AND j.run_after <= ? ' +
      'AND NOT EXISTS (SELECT 1 FROM jobs r WHERE r.status = ''running'' AND r.cpf_cnpj = j.cpf_cnpj) ' +
      'ORDER BY j.run_after, j.id LIMIT 1', [UnixNow]);
    if Result <> nil then
    begin
      Db.Exec('UPDATE jobs SET status = ''running'', attempts = attempts + 1, updated_at = ? WHERE id = ?',
        [NowISO, Result.Int64s['id']]);
      Result.Integers['attempts'] := Result.Integers['attempts'] + 1;
    end;
    Db.Commit;
  except
    Db.Rollback;
    FreeAndNil(Result);
    raise;
  end;
end;

procedure FinishJob(Id: Int64; const Status, Err: string; DelaySec: Integer = 0);
begin
  Db.Exec('UPDATE jobs SET status = ?, last_error = ?, run_after = ?, updated_at = ? WHERE id = ?',
    [Status, Err, UnixNow + DelaySec, NowISO, Id]);
  if DoneEvent <> nil then
  begin
    RTLEventSetEvent(DoneEvent);
  end;
  if (Status = 'queued') and (WakeEvent <> nil) then
    RTLEventSetEvent(WakeEvent);
end;

procedure RunJob(Job: TJSONObject);
var
  E: TKindEntry;
  Id: Int64;
  Attempts, Delay: Integer;
begin
  Id := Job.Int64s['id'];
  Attempts := Job.Integers['attempts'];
  if not FindKind(Job.Strings['kind'], E) then
  begin
    FinishJob(Id, 'failed', 'tipo de job desconhecido: ' + Job.Strings['kind']);
    Exit;
  end;
  try
    E.Proc(Job);
    FinishJob(Id, 'done', '');
  except
    on X: EJobRetry do
    begin
      if Attempts >= E.MaxAttempts then
      begin
        LogWarn('job falhou (tentativas esgotadas)', ['job', Id, 'kind', E.Kind, 'error', X.Message]);
        FinishJob(Id, 'failed', FixText(X.Message));
      end
      else
      begin
        Delay := X.DelaySec;
        if Delay <= 0 then
          Delay := 15 * Attempts * Attempts;
        LogInfo('job reagendado', ['job', Id, 'kind', E.Kind, 'attempt', Attempts, 'delay', Delay, 'error', X.Message]);
        FinishJob(Id, 'queued', FixText(X.Message), Delay);
      end;
    end;
    on X: Exception do
    begin
      LogError('job falhou', ['job', Id, 'kind', E.Kind, 'target', Job.Strings['target_id'], 'error', X.Message]);
      FinishJob(Id, 'failed', FixText(X.Message));
    end;
  end;
end;

procedure Housekeeping;
begin
  try
    Db.Exec('DELETE FROM jobs WHERE status IN (''done'', ''failed'') AND updated_at < ?',
      [DateTimeToISO(IncDay(Now, -7))]);
    PurgeExpiredTokens;
  except
    on E: Exception do
      LogWarn('limpeza falhou', ['error', E.Message]);
  end;
end;

{ TJobWorker }

constructor TJobWorker.Create(AIndex: Integer);
begin
  FIndex := AIndex;
  FreeOnTerminate := False;
  inherited Create(False);
end;

procedure TJobWorker.Execute;
var
  Job: TJSONObject;
  LastHousekeeping: QWord;
begin
  MaskFPUExceptions;
  LastHousekeeping := 0;
  while not Terminated and not Stopping do
  begin
    try
      if (FIndex = 0) and (GetTickCount64 - LastHousekeeping > 3600 * 1000) then
      begin
        Housekeeping;
        LastHousekeeping := GetTickCount64;
      end;
      Job := ClaimJob;
      if Job = nil then
      begin
        RTLEventWaitFor(WakeEvent, 1000);
        Continue;
      end;
      try
        RunJob(Job);
      finally
        Job.Free;
      end;
    except
      on E: Exception do
      begin
        LogError('worker', ['error', E.Message]);
        Sleep(1000);
      end;
    end;
  end;
end;

procedure StartWorkers(N: Integer);
var
  I: Integer;
begin
  // jobs que estavam rodando quando o processo parou voltam para a fila
  Db.Exec('UPDATE jobs SET status = ''queued'', updated_at = ? WHERE status = ''running''', [NowISO]);
  WakeEvent := RTLEventCreate;
  DoneEvent := RTLEventCreate;
  Workers := TList.Create;
  for I := 0 to N - 1 do
    Workers.Add(TJobWorker.Create(I));
end;

procedure StopWorkers;
var
  I: Integer;
begin
  if Workers = nil then Exit;
  Stopping := True;
  for I := 0 to Workers.Count - 1 do
  begin
    TThread(Workers[I]).Terminate;
    RTLEventSetEvent(WakeEvent);
  end;
  for I := 0 to Workers.Count - 1 do
  begin
    RTLEventSetEvent(WakeEvent);
    TThread(Workers[I]).WaitFor;
    TThread(Workers[I]).Free;
  end;
  FreeAndNil(Workers);
end;

end.
