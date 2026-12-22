{ Envio de NF-e/NFS-e por e-mail: o pedido vira um registro em "emails" e um
  job; cada tipo de documento registra como gerar os anexos (PDF e XML). }
unit DFe.Email;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, DFe.ACBr;

type
  { Monta assunto, corpo e anexos do documento }
  TEmailBuilder = procedure(const DocId: string; Opts: TJSONObject; out Assunto, Corpo: string;
    out Anexos: TMailAttachments);

procedure RegisterEmailBuilder(const Kind: string; Builder: TEmailBuilder);

{ Enfileira o envio; Body é o DfePedidoEnvioEmail (destinatarios: strings ou objetos com "email").
  Sem destinatários, usa DefaultTo. Devolve o EmailStatusResponse. }
function QueueEmail(const Kind, DocId, CpfCnpj: string; Body: TJSONObject; const DefaultTo: string;
  Logo: Boolean; const Rodape: string): TJSONObject;

implementation

uses
  DFe.Utils, DFe.Db, DFe.Log, DFe.Jobs;

type
  TBuilderEntry = record
    Kind: string;
    Builder: TEmailBuilder;
  end;

var
  Builders: array of TBuilderEntry;

procedure RegisterEmailBuilder(const Kind: string; Builder: TEmailBuilder);
begin
  SetLength(Builders, Length(Builders) + 1);
  Builders[High(Builders)].Kind := Kind;
  Builders[High(Builders)].Builder := Builder;
end;

function FindBuilder(const Kind: string): TEmailBuilder;
var
  I: Integer;
begin
  for I := 0 to High(Builders) do
    if Builders[I].Kind = Kind then
      Exit(Builders[I].Builder);
  Result := nil;
end;

function StatusResponse(const Id: string): TJSONObject;
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM emails WHERE id = ?', [Id]);
  Result := TJSONObject.Create;
  try
    Result.Strings['id'] := Id;
    Result.Strings['status'] := JStr(Row, 'status');
    JSetNullableStr(Result, 'status_message', JStr(Row, 'status_message'));
  finally
    Row.Free;
  end;
end;

function IsEmail(const S: string): Boolean;
var
  P: Integer;
begin
  P := Pos('@', S);
  Result := (P > 1) and (Pos('.', Copy(S, P + 1, MaxInt)) > 1) and (Pos(' ', S) = 0) and (Length(S) <= 254);
end;

function QueueEmail(const Kind, DocId, CpfCnpj: string; Body: TJSONObject; const DefaultTo: string;
  Logo: Boolean; const Rodape: string): TJSONObject;
var
  Dest: TJSONArray;
  L: TStringList;
  Payload: TJSONObject;
  I: Integer;
  E, Id: string;
  JobId: Int64;
begin
  if not SmtpConfigured then
    raise ApiError(400, 'smtp_nao_configurado', 'Envio de e-mail indisponível: configure DFE_SMTP_HOST e DFE_SMTP_FROM.');
  L := TStringList.Create;
  Payload := TJSONObject.Create;
  try
    Dest := JArr(Body, 'destinatarios');
    if Dest <> nil then
      for I := 0 to Dest.Count - 1 do
      begin
        if Dest.Items[I] is TJSONObject then
          E := Trim(JStr(TJSONObject(Dest.Items[I]), 'email'))
        else
          E := Trim(Dest.Items[I].AsString);
        if E <> '' then
        begin
          if not IsEmail(E) then
            raise ApiError(400, 'validacao', 'E-mail inválido: ' + E);
          L.Add(E);
        end;
      end;
    if (L.Count = 0) and IsEmail(Trim(DefaultTo)) then
      L.Add(Trim(DefaultTo));
    if L.Count = 0 then
      raise ApiError(400, 'validacao', 'Informe os destinatários: o documento não tem e-mail do destinatário/tomador.');
    if L.Count > 10 then
      raise ApiError(400, 'validacao', 'No máximo 10 destinatários.');
    Payload.Strings['kind'] := Kind;
    Payload.Strings['doc_id'] := DocId;
    Payload.Booleans['logotipo'] := Logo;
    Payload.Strings['mensagem_rodape'] := Rodape;
    Id := NewId('email');
    Db.Exec('INSERT INTO emails (id, documento, destinatarios, status, created_at, updated_at) VALUES (?, ?, ?, ''pending'', ?, ?)',
      [Id, Kind + '/' + DocId, L.CommaText, NowISO, NowISO]);
    JobId := EnqueueJob('email', Id, CpfCnpj + ':email', Payload.AsJSON);
  finally
    Payload.Free;
    L.Free;
  end;
  WaitJob(JobId, 5000);
  Result := StatusResponse(Id);
end;

procedure JobEmail(Job: TJSONObject);
var
  Row, P: TJSONObject;
  Id, Assunto, Corpo: string;
  Anexos: TMailAttachments;
  B: TEmailBuilder;
  L: TStringList;
begin
  Id := JStr(Job, 'target_id');
  Row := Db.QueryOne('SELECT * FROM emails WHERE id = ?', [Id]);
  if Row = nil then Exit;
  P := ParseJSONObject(JStr(Job, 'payload', '{}'));
  L := TStringList.Create;
  try
    Db.Exec('UPDATE emails SET status = ''sending'', updated_at = ? WHERE id = ?', [NowISO, Id]);
    try
      B := FindBuilder(JStr(P, 'kind'));
      if B = nil then
        raise Exception.Create('tipo de documento sem e-mail: ' + JStr(P, 'kind'));
      B(JStr(P, 'doc_id'), P, Assunto, Corpo, Anexos);
      L.CommaText := JStr(Row, 'destinatarios');
      SendMail(L, Assunto, Corpo, Anexos);
      Db.Exec('UPDATE emails SET status = ''sent'', status_message = NULL, updated_at = ? WHERE id = ?', [NowISO, Id]);
      LogInfo('e-mail enviado', ['id', Id, 'documento', JStr(Row, 'documento')]);
    except
      on E: Exception do
      begin
        if (JInt(Job, 'attempts', 1) < 3) and not (E is EApiError) then
        begin
          Db.Exec('UPDATE emails SET status = ''pending'', status_message = ?, updated_at = ? WHERE id = ?',
            [E.Message, NowISO, Id]);
          raise EJobRetry.Create(E.Message, 60);
        end;
        Db.Exec('UPDATE emails SET status = ''failed'', status_message = ?, updated_at = ? WHERE id = ?',
          [E.Message, NowISO, Id]);
        LogWarn('e-mail falhou', ['id', Id, 'error', E.Message]);
      end;
    end;
  finally
    L.Free;
    P.Free;
    Row.Free;
  end;
end;

initialization
  RegisterJobKind('email', @JobEmail, 3);
end.
