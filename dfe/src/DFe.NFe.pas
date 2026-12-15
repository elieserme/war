{ Endpoints de NF-e (modelo 55) da ACBr API, com o ACBrNFe.

  A emissão grava a nota assinada e validada como "pendente" e enfileira o
  envio à SEFAZ; a resposta espera até DFE_SYNC_WAIT_MS pelo resultado. Uma
  nova tentativa (falha de comunicação) consulta antes pela chave, para não
  emitir em duplicidade. Eventos (cancelamento, carta de correção) e
  inutilizações seguem o mesmo caminho. }
unit DFe.NFe;

{$mode objfpc}{$H+}

interface

procedure RegisterNFeRoutes;

{ PDF e XML da NF-e, usados também pelo envio de e-mail }
function NFeDanfePDF(const Id: string; Logo: Boolean = True; const Rodape: string = ''): RawByteString;
function NFeXmlAutorizado(const Id: string): RawByteString;

implementation

uses
  Classes, SysUtils, DateUtils, StrUtils, fpjson,
  ACBrNFe, ACBrNFeNotasFiscais, ACBrNFeDANFeFPDF, ACBrDFe.Conversao, ACBrDFeException,
  DFe.Utils, DFe.Config, DFe.Db, DFe.Http, DFe.Api, DFe.Log, DFe.Jobs, DFe.ACBr, DFe.Email;

const
  MaxAttempts = 6;
  TipoCancelamento = '110111';
  TipoCCe = '110110';
  TipoInutilizacao = 'inutilizacao';

{ ---------- utilidades ---------- }

{ cStat vai até 999: conjuntos Pascal só cobrem 0..255 }
function IntIn(V: Integer; const L: array of Integer): Boolean;
var
  I: Integer;
begin
  for I := 0 to High(L) do
    if L[I] = V then Exit(True);
  Result := False;
end;

function TagXML(const XML, Tag: string): string;
var
  P, Q: Integer;
  Close: string;
begin
  Result := '';
  P := Pos('<' + Tag + ' ', XML);
  if P = 0 then P := Pos('<' + Tag + '>', XML);
  if P = 0 then Exit;
  Close := '</' + Tag + '>';
  Q := PosEx(Close, XML, P);
  if Q = 0 then Exit;
  Result := Copy(XML, P, Q + Length(Close) - P);
end;

function WithDecl(const XML: string): string;
begin
  if (XML = '') or (Copy(XML, 1, 5) = '<?xml') then
    Result := XML
  else
    Result := '<?xml version="1.0" encoding="UTF-8"?>' + XML;
end;

function AmbCode(const Amb: string): Integer;
begin
  if Amb = 'producao' then Result := 1 else Result := 2;
end;

function IsCommError(E: Exception): Boolean;
var
  M: string;
begin
  M := LowerCase(E.Message);
  Result := (E is EACBrDFeExceptionTimeOut) or (Pos('timeout', M) > 0) or (Pos('tempo', M) > 0) or
    (Pos('socket', M) > 0) or (Pos('conex', M) > 0) or (Pos('connect', M) > 0) or
    (Pos('http', M) > 0) or (Pos('ssl', M) > 0) or (Pos('resolve', M) > 0);
end;

function GetNFeRow(const Id: string): TJSONObject;
begin
  Result := Db.QueryOne('SELECT * FROM nfe WHERE id = ?', [Id]);
  if Result = nil then
    raise ApiError(404, 'nfe_nao_encontrada', 'NF-e não encontrada: ' + Id);
end;

function DfeJSON(Row: TJSONObject): TJSONObject;
var
  A: string;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['status'] := JStr(Row, 'status');
  JSetNullableStr(Result, 'referencia', JStr(Row, 'referencia'));
  JSetNullableStr(Result, 'data_emissao', JStr(Row, 'data_emissao'));
  Result.Integers['modelo'] := JInt(Row, 'modelo', 55);
  Result.Integers['serie'] := JInt(Row, 'serie');
  Result.Integers['numero'] := JInt(Row, 'numero');
  Result.Integers['tipo_emissao'] := JInt(Row, 'tipo_emissao', 1);
  Result.Add('valor_total', TDFeJSONFloat.Create(JFloat(Row, 'valor_total')));
  JSetNullableStr(Result, 'chave', JStr(Row, 'chave'));
  A := JStr(Row, 'autorizacao');
  if A <> '' then
    Result.Add('autorizacao', ParseJSONObject(A))
  else
    Result.Add('autorizacao', TJSONNull.Create);
end;

function EventoJSON(Row: TJSONObject): TJSONObject;
var
  D: TJSONObject;
  Autor: TJSONObject;
  Cat: string;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  Result.Strings['status'] := JStr(Row, 'status');
  Autor := TJSONObject.Create;
  Autor.Strings['cpf_cnpj'] := JStr(Row, 'cpf_cnpj');
  Result.Add('autor', Autor);
  JSetNullableStr(Result, 'chave_acesso', JStr(Row, 'chave_acesso'));
  JSetNullableStr(Result, 'data_evento', JStr(Row, 'data_evento'));
  if JHas(Row, 'numero_sequencial') then
    Result.Integers['numero_sequencial'] := JInt(Row, 'numero_sequencial')
  else
    Result.Add('numero_sequencial', TJSONNull.Create);
  JSetNullableStr(Result, 'data_recebimento', JStr(Row, 'data_recebimento'));
  Result.Integers['codigo_status'] := JInt(Row, 'codigo_status');
  JSetNullableStr(Result, 'motivo_status', JStr(Row, 'motivo_status'));
  JSetNullableStr(Result, 'numero_protocolo', JStr(Row, 'numero_protocolo'));
  Result.Integers['codigo_mensagem'] := JInt(Row, 'codigo_mensagem');
  JSetNullableStr(Result, 'mensagem', JStr(Row, 'mensagem'));
  JSetNullableStr(Result, 'tipo_evento', JStr(Row, 'tipo_evento'));
  Cat := JStr(Row, 'categoria');
  D := ParseJSONObject(JStr(Row, 'dados', '{}'));
  try
    if Cat = 'cancelamento' then
    begin
      JSetNullableStr(Result, 'justificativa', JStr(D, 'justificativa'));
      JSetNullableStr(Result, 'chave_substituta', JStr(D, 'chave_substituta'));
    end
    else if Cat = 'carta-correcao' then
      JSetNullableStr(Result, 'correcao', JStr(D, 'correcao'))
    else if Cat = 'inutilizacao' then
    begin
      Result.Strings['cnpj'] := JStr(D, 'cnpj');
      Result.Integers['ano'] := JInt(D, 'ano');
      Result.Integers['modelo'] := JInt(D, 'modelo', 55);
      Result.Integers['serie'] := JInt(D, 'serie');
      Result.Integers['numero_inicial'] := JInt(D, 'numero_inicial');
      Result.Integers['numero_final'] := JInt(D, 'numero_final');
      Result.Strings['justificativa'] := JStr(D, 'justificativa');
    end;
  finally
    D.Free;
  end;
end;

procedure SendEvento(Res: THttpResponse; const Id: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM nfe_eventos WHERE id = ?', [Id]);
  if Row = nil then
    raise ApiError(404, 'evento_nao_encontrado', 'Evento não encontrado: ' + Id);
  try
    Res.SendJSON(EventoJSON(Row));
  finally
    Row.Free;
  end;
end;

procedure SendNFe(Res: THttpResponse; const Id: string);
var
  Row: TJSONObject;
begin
  Row := GetNFeRow(Id);
  try
    Res.SendJSON(DfeJSON(Row));
  finally
    Row.Free;
  end;
end;

{ Erros de schema/regra do ACBr viram uma lista de mensagens }
function ValidationError(const Msg: string; const Detail: string): EApiError;
var
  L: TStringList;
  I: Integer;
begin
  Result := ApiError(400, 'validacao', Msg);
  L := TStringList.Create;
  try
    L.Text := Detail;
    for I := 0 to L.Count - 1 do
      if Trim(L[I]) <> '' then
        Result.AddDetail(Trim(L[I]));
  finally
    L.Free;
  end;
end;

{ ---------- montagem da NF-e a partir do pedido ---------- }

procedure SetIfMissing(O: TJSONObject; const Name, Value: string);
begin
  if (Value <> '') and (Trim(JStr(O, Name)) = '') then
    O.Strings[Name] := Value;
end;

{ Completa o emitente com o cadastro da empresa (como faz a ACBr API) }
procedure CompleteInfNFe(Inf: TJSONObject; const CpfCnpj, Amb: string);
var
  Emp, Cfg, End_, Emit, Ender, Ide, Resp: TJSONObject;
begin
  Emp := GetEmpresa(CpfCnpj);
  Cfg := GetEmpresaConfig(CpfCnpj, 'nfe');
  try
    End_ := JObj(Emp, 'endereco');
    Emit := JObj(Inf, 'emit');
    SetIfMissing(Emit, 'xNome', JStr(Emp, 'nome_razao_social'));
    SetIfMissing(Emit, 'xFant', JStr(Emp, 'nome_fantasia'));
    SetIfMissing(Emit, 'IE', OnlyDigits(JStr(Emp, 'inscricao_estadual')));
    SetIfMissing(Emit, 'IM', JStr(Emp, 'inscricao_municipal'));
    if not JHas(Emit, 'CRT') then
      Emit.Integers['CRT'] := JInt(Cfg, 'CRT', 3);
    Ender := JObj(Emit, 'enderEmit');
    if Ender = nil then
    begin
      Ender := TJSONObject.Create;
      Emit.Add('enderEmit', Ender);
    end;
    if End_ <> nil then
    begin
      SetIfMissing(Ender, 'xLgr', JStr(End_, 'logradouro'));
      SetIfMissing(Ender, 'nro', JStr(End_, 'numero'));
      SetIfMissing(Ender, 'xCpl', JStr(End_, 'complemento'));
      SetIfMissing(Ender, 'xBairro', JStr(End_, 'bairro'));
      SetIfMissing(Ender, 'cMun', JStr(End_, 'codigo_municipio'));
      SetIfMissing(Ender, 'xMun', JStr(End_, 'cidade'));
      SetIfMissing(Ender, 'UF', UpperCase(JStr(End_, 'uf')));
      SetIfMissing(Ender, 'CEP', OnlyDigits(JStr(End_, 'cep')));
      SetIfMissing(Ender, 'cPais', JStr(End_, 'codigo_pais'));
      SetIfMissing(Ender, 'xPais', JStr(End_, 'pais'));
      SetIfMissing(Ender, 'fone', OnlyDigits(JStr(Emp, 'fone')));
    end;
    Ide := JObj(Inf, 'ide');
    if Ide = nil then
      raise ApiError(400, 'validacao', 'O grupo infNFe.ide é obrigatório.');
    Ide.Integers['tpAmb'] := AmbCode(Amb);
    if not JHas(Ide, 'mod') then Ide.Integers['mod'] := 55;
    if not JHas(Ide, 'tpEmis') then Ide.Integers['tpEmis'] := 1;
    SetIfMissing(Ide, 'verProc', 'dfe');
    if not JHas(Ide, 'procEmi') then Ide.Integers['procEmi'] := 0;
    if (JObj(Inf, 'infRespTec') = nil) and (Config.RespTecCNPJ <> '') then
    begin
      Resp := TJSONObject.Create;
      Resp.Strings['CNPJ'] := Config.RespTecCNPJ;
      Resp.Strings['xContato'] := Config.RespTecContato;
      Resp.Strings['email'] := Config.RespTecEmail;
      Resp.Strings['fone'] := OnlyDigits(Config.RespTecFone);
      Inf.Add('infRespTec', Resp);
    end;
  finally
    Emp.Free;
    Cfg.Free;
  end;
end;

function EmitDoc(Inf: TJSONObject): string;
var
  Emit: TJSONObject;
begin
  Emit := JObj(Inf, 'emit');
  if Emit = nil then
    raise ApiError(400, 'validacao', 'O grupo infNFe.emit é obrigatório.');
  Result := NormalizeDoc(JStr(Emit, 'CNPJ'));
  if Result = '' then Result := NormalizeDoc(JStr(Emit, 'CPF'));
  if not IsCpfCnpj(Result) then
    raise ApiError(400, 'validacao', 'Informe infNFe.emit.CNPJ (ou CPF).');
end;

{ Carrega o pedido no ACBrNFe. Com Assinar, assina e valida no schema. }
procedure LoadPedido(N: TACBrNFe; Pedido: TJSONObject; Assinar: Boolean);
var
  Wrap, NFe: TJSONObject;
begin
  Wrap := TJSONObject.Create;
  try
    NFe := TJSONObject.Create;
    Wrap.Add('NFe', NFe);
    NFe.Add('infNFe', JObj(Pedido, 'infNFe').Clone);
    if JObj(Pedido, 'infNFeSupl') <> nil then
      NFe.Add('infNFeSupl', JObj(Pedido, 'infNFeSupl').Clone);
    try
      N.NotasFiscais.Clear;
      N.NotasFiscais.LoadFromJSON(Wrap.AsJSON);
    except
      on E: Exception do
        raise ApiError(400, 'validacao', 'Não foi possível ler a NF-e: ' + E.Message);
    end;
  finally
    Wrap.Free;
  end;
  if not Assinar then
  begin
    N.NotasFiscais[0].GerarXML;
    Exit;
  end;
  try
    N.NotasFiscais.Assinar;
  except
    on E: EApiError do raise;
    on E: Exception do
      raise ApiError(400, 'assinatura', 'Não foi possível assinar a NF-e: ' + E.Message);
  end;
  try
    N.NotasFiscais.Validar;
  except
    on E: Exception do
      raise ValidationError('A NF-e não passou na validação do schema.',
        IfThen(N.NotasFiscais[0].ErroValidacao <> '', N.NotasFiscais[0].ErroValidacao, E.Message));
  end;
end;

{ Grava a NF-e pendente; devolve o id }
function InsertNFe(N: TACBrNFe; Idx: Integer; const CpfCnpj, Amb, Ref, LoteId: string; Pedido: TJSONObject): string;
var
  NF: NotaFiscal;
  Ide: TJSONObject;
begin
  NF := N.NotasFiscais[Idx];
  Ide := JObj(JObj(Pedido, 'infNFe'), 'ide');
  Result := NewId('nfe');
  Db.Exec('INSERT INTO nfe (id, cpf_cnpj, ambiente, status, referencia, modelo, serie, numero, tipo_emissao, chave, ' +
    'data_emissao, valor_total, lote_id, request, xml_nota, dest_email, created_at, updated_at) ' +
    'VALUES (?, ?, ?, ''pendente'', NULLIF(?, ''''), ?, ?, ?, ?, ?, ?, ?, NULLIF(?, ''''), ?, ?, ?, ?, ?)',
    [Result, CpfCnpj, Amb, Ref, NF.NFe.Ide.modelo, NF.NFe.Ide.serie, NF.NFe.Ide.nNF,
     JInt(Ide, 'tpEmis', 1), OnlyDigits(NF.NFe.infNFe.ID), DateTimeToISO(NF.NFe.Ide.dEmi),
     NF.NFe.Total.ICMSTot.vNF, LoteId, Pedido.AsJSON, NF.XMLAssinado,
     NF.NFe.Dest.Email, NowISO, NowISO]);
end;

{ ---------- resultado da SEFAZ ---------- }

function AutorizacaoJSON(N: TACBrNFe; Idx: Integer; const Status: string; const Amb, CpfCnpj: string;
  CStat: Integer; const XMotivo: string): TJSONObject;
var
  NF: NotaFiscal;
  Autor: TJSONObject;
begin
  NF := N.NotasFiscais[Idx];
  Result := TJSONObject.Create;
  Result.Strings['id'] := NewId('aut');
  Result.Strings['ambiente'] := Amb;
  Result.Strings['status'] := Status;
  Autor := TJSONObject.Create;
  Autor.Strings['cpf_cnpj'] := CpfCnpj;
  Result.Add('autor', Autor);
  Result.Strings['chave_acesso'] := OnlyDigits(NF.NFe.infNFe.ID);
  Result.Strings['data_evento'] := NowISO;
  Result.Add('numero_sequencial', TJSONNull.Create);
  if NF.NFe.procNFe.dhRecbto > 0 then
    Result.Strings['data_recebimento'] := DateTimeToISO(NF.NFe.procNFe.dhRecbto)
  else
    Result.Add('data_recebimento', TJSONNull.Create);
  Result.Integers['codigo_status'] := CStat;
  Result.Strings['motivo_status'] := XMotivo;
  JSetNullableStr(Result, 'numero_protocolo', NF.NFe.procNFe.nProt);
  Result.Integers['codigo_mensagem'] := NF.NFe.procNFe.cMsg;
  JSetNullableStr(Result, 'mensagem', NF.NFe.procNFe.xMsg);
  Result.Strings['tipo_evento'] := 'autorizacao';
  JSetNullableStr(Result, 'digest_value', NF.NFe.procNFe.digVal);
  Result.Add('alertas', TJSONArray.Create);
end;

function StatusDoCStat(CStat: Integer): string;
begin
  case CStat of
    100, 150: Result := 'autorizado';
    101, 151, 155: Result := 'cancelado';
    110, 205, 301, 302, 303: Result := 'denegado';
  else
    Result := 'rejeitado';
  end;
end;

{ Aplica a resposta (protocolo da nota idx) no registro }
procedure SaveNFeResult(N: TACBrNFe; Idx: Integer; const Id: string; LoteCStat: Integer; const LoteMotivo: string);
var
  Row, Aut: TJSONObject;
  NF: NotaFiscal;
  CStat: Integer;
  XMotivo, Status, XmlNota, XmlProt: string;
begin
  Row := GetNFeRow(Id);
  try
    NF := N.NotasFiscais[Idx];
    CStat := NF.NFe.procNFe.cStat;
    XMotivo := NF.NFe.procNFe.xMotivo;
    if CStat = 0 then
    begin
      // o lote inteiro foi rejeitado (sem protocolo da nota)
      CStat := LoteCStat;
      XMotivo := LoteMotivo;
    end;
    Status := StatusDoCStat(CStat);
    Aut := AutorizacaoJSON(N, Idx, IfThen(Status = 'rejeitado', 'rejeitado', 'registrado'),
      JStr(Row, 'ambiente'), JStr(Row, 'cpf_cnpj'), CStat, XMotivo);
    try
      XmlNota := JStr(Row, 'xml_nota');
      XmlProt := '';
      if AnsiMatchStr(Status, ['autorizado', 'denegado', 'cancelado']) then
      begin
        XmlProt := NF.NFe.procNFe.XML_prot;
        if XmlProt = '' then XmlProt := TagXML(NF.XMLOriginal, 'protNFe');
        if Pos('<nfeProc', NF.XMLOriginal) > 0 then
          XmlNota := NF.XMLOriginal;
      end;
      Db.Exec('UPDATE nfe SET status = ?, autorizacao = ?, xml_nota = ?, xml_protocolo = NULLIF(?, ''''), updated_at = ? WHERE id = ?',
        [Status, Aut.AsJSON, XmlNota, XmlProt, NowISO, Id]);
    finally
      Aut.Free;
    end;
    LogInfo('nfe processada', ['id', Id, 'status', Status, 'cstat', CStat, 'motivo', XMotivo]);
  finally
    Row.Free;
  end;
end;

procedure SaveNFeError(const Id, AMsg: string);
var
  Msg: string;
  Row, Aut, Autor: TJSONObject;
begin
  Msg := FixText(AMsg);
  Row := Db.QueryOne('SELECT ambiente, cpf_cnpj, chave FROM nfe WHERE id = ?', [Id]);
  if Row = nil then Exit;
  Aut := TJSONObject.Create;
  try
    Aut.Strings['id'] := NewId('aut');
    Aut.Strings['ambiente'] := JStr(Row, 'ambiente');
    Aut.Strings['status'] := 'erro';
    Autor := TJSONObject.Create;
    Autor.Strings['cpf_cnpj'] := JStr(Row, 'cpf_cnpj');
    Aut.Add('autor', Autor);
    Aut.Strings['chave_acesso'] := JStr(Row, 'chave');
    Aut.Strings['data_evento'] := NowISO;
    Aut.Integers['codigo_status'] := 0;
    Aut.Strings['motivo_status'] := Msg;
    Aut.Integers['codigo_mensagem'] := 0;
    Aut.Strings['mensagem'] := Msg;
    Aut.Strings['tipo_evento'] := 'autorizacao';
    Aut.Add('alertas', TJSONArray.Create);
    Db.Exec('UPDATE nfe SET status = ''erro'', autorizacao = ?, updated_at = ? WHERE id = ?', [Aut.AsJSON, NowISO, Id]);
  finally
    Aut.Free;
    Row.Free;
  end;
  LogWarn('nfe com erro', ['id', Id, 'error', Msg]);
end;

{ Consulta a NF-e carregada em N pela chave e grava se já tiver protocolo; True = resolvida }
function ConsultarEGravar(N: TACBrNFe; Idx: Integer; const Id: string): Boolean;
var
  CStat: Integer;
begin
  N.WebServices.Consulta.Clear;
  N.WebServices.Consulta.NFeChave := OnlyDigits(N.NotasFiscais[Idx].NFe.infNFe.ID);
  N.WebServices.Consulta.Executar;
  CStat := N.WebServices.Consulta.cStat;
  Result := IntIn(CStat, [100, 101, 110, 150, 151, 155, 205, 301, 302, 303]);
  if Result then
  begin
    if N.NotasFiscais[Idx].NFe.procNFe.cStat = 0 then
    begin
      N.NotasFiscais[Idx].NFe.procNFe.cStat := CStat;
      N.NotasFiscais[Idx].NFe.procNFe.xMotivo := N.WebServices.Consulta.XMotivo;
      N.NotasFiscais[Idx].NFe.procNFe.nProt := N.WebServices.Consulta.Protocolo;
      N.NotasFiscais[Idx].NFe.procNFe.dhRecbto := N.WebServices.Consulta.DhRecbto;
    end;
    SaveNFeResult(N, Idx, Id, CStat, N.WebServices.Consulta.XMotivo);
  end;
end;

{ ---------- jobs ---------- }

procedure JobEmitir(Job: TJSONObject);
var
  Row: TJSONObject;
  N: TACBrNFe;
  Id: string;
  Attempt: Integer;
  LoteCStat: Integer;
  LoteMotivo: string;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Row := Db.QueryOne('SELECT * FROM nfe WHERE id = ?', [Id]);
  if Row = nil then Exit;
  N := nil;
  try
    if JStr(Row, 'status') <> 'pendente' then Exit;
    try
      N := NewNFe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'));
      N.NotasFiscais.LoadFromString(JStr(Row, 'xml_nota'));
      // numa nova tentativa a nota pode já ter chegado à SEFAZ
      if (Attempt > 1) and ConsultarEGravar(N, 0, Id) then Exit;

      N.WebServices.Enviar.Clear;
      N.WebServices.Retorno.Clear;
      N.WebServices.Enviar.Lote := IntToStr(JInt(Job, 'id'));
      N.WebServices.Enviar.Sincrono := True;
      N.WebServices.Enviar.Executar;
      LoteCStat := N.WebServices.Enviar.cStat;
      LoteMotivo := N.WebServices.Enviar.xMotivo;
      if (N.WebServices.Enviar.Recibo <> '') and (LoteCStat = 103) then
      begin
        N.WebServices.Retorno.Recibo := N.WebServices.Enviar.Recibo;
        N.WebServices.Retorno.Executar;
        LoteCStat := N.WebServices.Retorno.cStat;
        LoteMotivo := N.WebServices.Retorno.xMotivo;
      end;
      // duplicidade: a SEFAZ já tem a nota; busca o protocolo
      if IntIn(N.NotasFiscais[0].NFe.procNFe.cStat, [204, 539]) then
        if ConsultarEGravar(N, 0, Id) then Exit;
      if (LoteCStat = 0) and (N.NotasFiscais[0].NFe.procNFe.cStat = 0) then
        raise EJobRetry.Create('SEFAZ sem resposta', 0);
      SaveNFeResult(N, 0, Id, LoteCStat, LoteMotivo);
    except
      on E: EApiError do
        SaveNFeError(Id, E.Message);
      on E: Exception do
      begin
        if (Attempt < MaxAttempts) and ((E is EJobRetry) or IsCommError(E)) then
          raise EJobRetry.Create(E.Message, 0);
        SaveNFeError(Id, E.Message);
      end;
    end;
  finally
    N.Free;
    Row.Free;
  end;
end;

procedure SaveEventoResult(const Id, Status: string; CStat: Integer; const XMotivo, NProt: string;
  DhReg: TDateTime; const XML: string);
begin
  Db.Exec('UPDATE nfe_eventos SET status = ?, codigo_status = ?, motivo_status = ?, numero_protocolo = NULLIF(?, ''''), ' +
    'data_recebimento = NULLIF(?, ''''), xml = NULLIF(?, ''''), updated_at = ? WHERE id = ?',
    [Status, CStat, XMotivo, NProt, DateTimeToISO(DhReg), XML, NowISO, Id]);
end;

procedure SaveEventoError(const Id, AMsg: string);
var
  Msg: string;
begin
  Msg := FixText(AMsg);
  Db.Exec('UPDATE nfe_eventos SET status = ''erro'', motivo_status = ?, mensagem = ?, updated_at = ? WHERE id = ?',
    [Msg, Msg, NowISO, Id]);
  LogWarn('evento com erro', ['id', Id, 'error', Msg]);
end;

procedure JobEvento(Job: TJSONObject);
var
  Row, D: TJSONObject;
  N: TACBrNFe;
  Id, Cat, Chave: string;
  Attempt, Code: Integer;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Row := Db.QueryOne('SELECT * FROM nfe_eventos WHERE id = ?', [Id]);
  if Row = nil then Exit;
  N := nil;
  D := nil;
  try
    if JStr(Row, 'status') <> 'pendente' then Exit;
    Cat := JStr(Row, 'categoria');
    D := ParseJSONObject(JStr(Row, 'dados', '{}'));
    Chave := JStr(Row, 'chave_acesso');
    try
      N := NewNFe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), '');
      N.EventoNFe.Evento.Clear;
      N.EventoNFe.idLote := JInt(Job, 'id');
      with N.EventoNFe.Evento.New do
      begin
        InfEvento.CNPJ := JStr(Row, 'cpf_cnpj');
        InfEvento.cOrgao := StrToIntDef(Copy(Chave, 1, 2), 0);
        InfEvento.chNFe := Chave;
        InfEvento.dhEvento := ISOToDateTime(JStr(Row, 'data_evento'), Now);
        InfEvento.nSeqEvento := JInt(Row, 'numero_sequencial', 1);
        InfEvento.tpAmb := AmbienteFromStr(JStr(Row, 'ambiente'));
        if Cat = 'cancelamento' then
        begin
          InfEvento.tpEvento := teCancelamento;
          InfEvento.detEvento.nProt := JStr(D, 'nProt');
          InfEvento.detEvento.xJust := JStr(D, 'justificativa');
        end
        else
        begin
          InfEvento.tpEvento := teCCe;
          InfEvento.detEvento.xCorrecao := JStr(D, 'correcao');
        end;
      end;
      N.WebServices.EnvEvento.idLote := JInt(Job, 'id');
      N.WebServices.EnvEvento.Executar;
      if N.WebServices.EnvEvento.EventoRetorno.retEvento.Count > 0 then
      begin
        with N.WebServices.EnvEvento.EventoRetorno.retEvento.Items[0].RetInfEvento do
        begin
          Code := cStat;
          if IntIn(Code, [135, 136, 155]) then
          begin
            SaveEventoResult(Id, 'registrado', Code, xMotivo, nProt, dhRegEvento, XML);
            if Cat = 'cancelamento' then
              Db.Exec('UPDATE nfe SET status = ''cancelado'', updated_at = ? WHERE id = ?',
                [NowISO, JStr(Row, 'nfe_id')]);
          end
          else if Code = 573 then // duplicidade: registrado numa tentativa anterior
          begin
            SaveEventoResult(Id, 'registrado', Code, xMotivo, nProt, dhRegEvento, '');
            if Cat = 'cancelamento' then
              Db.Exec('UPDATE nfe SET status = ''cancelado'', updated_at = ? WHERE id = ?',
                [NowISO, JStr(Row, 'nfe_id')]);
          end
          else
            SaveEventoResult(Id, 'rejeitado', Code, xMotivo, '', dhRegEvento, '');
        end;
      end
      else if N.WebServices.EnvEvento.cStat > 0 then
        SaveEventoResult(Id, 'rejeitado', N.WebServices.EnvEvento.cStat, N.WebServices.EnvEvento.xMotivo, '', 0, '')
      else
        raise EJobRetry.Create('SEFAZ sem resposta', 0);
      LogInfo('evento processado', ['id', Id, 'categoria', Cat]);
    except
      on E: EApiError do
        SaveEventoError(Id, E.Message);
      on E: Exception do
      begin
        if (Attempt < MaxAttempts) and ((E is EJobRetry) or IsCommError(E)) then
          raise EJobRetry.Create(E.Message, 0);
        SaveEventoError(Id, E.Message);
      end;
    end;
  finally
    D.Free;
    N.Free;
    Row.Free;
  end;
end;

procedure JobInutilizacao(Job: TJSONObject);
var
  Row, D: TJSONObject;
  N: TACBrNFe;
  Id: string;
  Attempt, Code: Integer;
  Inu: TObject;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Row := Db.QueryOne('SELECT * FROM nfe_eventos WHERE id = ?', [Id]);
  if Row = nil then Exit;
  N := nil;
  D := nil;
  Inu := nil;
  try
    if JStr(Row, 'status') <> 'pendente' then Exit;
    D := ParseJSONObject(JStr(Row, 'dados', '{}'));
    try
      N := NewNFe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'));
      with N.WebServices.Inutilizacao do
      begin
        CNPJ := JStr(D, 'cnpj');
        Modelo := JInt(D, 'modelo', 55);
        Serie := JInt(D, 'serie');
        Ano := JInt(D, 'ano') mod 100;
        NumeroInicial := JInt(D, 'numero_inicial');
        NumeroFinal := JInt(D, 'numero_final');
        Justificativa := JStr(D, 'justificativa');
        Executar;
        Code := cStat;
        if Code = 102 then
          SaveEventoResult(Id, 'registrado', Code, xMotivo, Protocolo, dhRecbto, XML_ProcInutNFe)
        else if Code = 563 then // já inutilizada (tentativa anterior)
          SaveEventoResult(Id, 'registrado', Code, xMotivo, Protocolo, dhRecbto, XML_ProcInutNFe)
        else if Code > 0 then
          SaveEventoResult(Id, 'rejeitado', Code, xMotivo, '', dhRecbto, '')
        else
          raise EJobRetry.Create('SEFAZ sem resposta', 0);
      end;
    except
      on E: EApiError do
        SaveEventoError(Id, E.Message);
      on E: Exception do
      begin
        // rejeição levanta exceção no ACBr mas tem cStat: não é falha de comunicação
        if (N <> nil) and (N.WebServices.Inutilizacao.cStat > 0) then
          SaveEventoResult(Id, 'rejeitado', N.WebServices.Inutilizacao.cStat, N.WebServices.Inutilizacao.xMotivo, '', 0, '')
        else if (Attempt < MaxAttempts) and ((E is EJobRetry) or IsCommError(E)) then
          raise EJobRetry.Create(E.Message, 0)
        else
          SaveEventoError(Id, E.Message);
      end;
    end;
  finally
    Inu.Free;
    D.Free;
    N.Free;
    Row.Free;
  end;
end;

procedure JobLote(Job: TJSONObject);
var
  Lote, Notas, Recibo: TJSONObject;
  Rows: TJSONArray;
  N: TACBrNFe;
  Id, Chave: string;
  Attempt, I, J, LoteCStat: Integer;
  LoteMotivo: string;
  Found: Boolean;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Lote := Db.QueryOne('SELECT * FROM lotes WHERE id = ?', [Id]);
  if Lote = nil then Exit;
  Rows := nil;
  N := nil;
  Notas := nil;
  try
    if JStr(Lote, 'status') <> 'pendente' then Exit;
    Rows := Db.Query('SELECT id, xml_nota, chave FROM nfe WHERE lote_id = ? AND status = ''pendente'' ORDER BY created_at', [Id]);
    if Rows.Count = 0 then
    begin
      Db.Exec('UPDATE lotes SET status = ''processado'', updated_at = ? WHERE id = ?', [NowISO, Id]);
      Exit;
    end;
    try
      N := NewNFe(JStr(Lote, 'cpf_cnpj'), JStr(Lote, 'ambiente'));
      for I := 0 to Rows.Count - 1 do
        N.NotasFiscais.LoadFromString(JStr(Rows.Objects[I], 'xml_nota'));
      if Attempt > 1 then
      begin
        // numa nova tentativa, resolve pela consulta as que já chegaram
        for I := N.NotasFiscais.Count - 1 downto 0 do
          if ConsultarEGravar(N, I, JStr(Rows.Objects[I], 'id')) then
          begin
            N.NotasFiscais.Delete(I);
            Rows.Delete(I);
          end;
        if N.NotasFiscais.Count = 0 then
        begin
          Db.Exec('UPDATE lotes SET status = ''processado'', updated_at = ? WHERE id = ?', [NowISO, Id]);
          Exit;
        end;
      end;
      N.WebServices.Enviar.Clear;
      N.WebServices.Retorno.Clear;
      N.WebServices.Enviar.Lote := IntToStr(JInt(Job, 'id'));
      N.WebServices.Enviar.Sincrono := N.NotasFiscais.Count = 1;
      N.WebServices.Enviar.Executar;
      LoteCStat := N.WebServices.Enviar.cStat;
      LoteMotivo := N.WebServices.Enviar.xMotivo;
      Recibo := TJSONObject.Create;
      try
        Recibo.Strings['numero'] := N.WebServices.Enviar.Recibo;
        if (N.WebServices.Enviar.Recibo <> '') and (LoteCStat = 103) then
        begin
          N.WebServices.Retorno.Recibo := N.WebServices.Enviar.Recibo;
          N.WebServices.Retorno.Executar;
          LoteCStat := N.WebServices.Retorno.cStat;
          LoteMotivo := N.WebServices.Retorno.xMotivo;
        end;
        if LoteCStat = 0 then
          raise EJobRetry.Create('SEFAZ sem resposta', 0);
        Recibo.Integers['codigo_status'] := LoteCStat;
        Recibo.Strings['motivo_status'] := LoteMotivo;
        Recibo.Strings['data_recebimento'] := DateTimeToISO(N.WebServices.Enviar.dhRecbto);
        Recibo.Integers['codigo_mensagem'] := 0;
        Recibo.Add('mensagem', TJSONNull.Create);
        for I := 0 to N.NotasFiscais.Count - 1 do
        begin
          Chave := OnlyDigits(N.NotasFiscais[I].NFe.infNFe.ID);
          Found := False;
          for J := 0 to Rows.Count - 1 do
            if JStr(Rows.Objects[J], 'chave') = Chave then
            begin
              SaveNFeResult(N, I, JStr(Rows.Objects[J], 'id'), LoteCStat, LoteMotivo);
              Found := True;
              Break;
            end;
          if not Found then
            LogWarn('nota do lote sem registro', ['lote', Id, 'chave', Chave]);
        end;
        Db.Exec('UPDATE lotes SET status = ''processado'', recibo = ?, updated_at = ? WHERE id = ?',
          [Recibo.AsJSON, NowISO, Id]);
      finally
        Recibo.Free;
      end;
    except
      on E: Exception do
      begin
        if not (E is EApiError) and (Attempt < MaxAttempts) and ((E is EJobRetry) or IsCommError(E)) then
          raise EJobRetry.Create(E.Message, 0);
        Db.Exec('UPDATE lotes SET status = ''erro'', updated_at = ? WHERE id = ?', [NowISO, Id]);
        for I := 0 to Rows.Count - 1 do
          SaveNFeError(JStr(Rows.Objects[I], 'id'), E.Message);
      end;
    end;
  finally
    Notas.Free;
    N.Free;
    Rows.Free;
    Lote.Free;
  end;
end;

{ ---------- handlers: emissão ---------- }

function ReferenciaExistente(const CpfCnpj, Ref: string): string;
begin
  Result := '';
  if Ref <> '' then
    Result := Db.QueryValue('SELECT id FROM nfe WHERE cpf_cnpj = ? AND referencia = ?', [CpfCnpj, Ref], '');
end;

procedure HandleEmitir(Req: THttpRequest; Res: THttpResponse);
var
  B: TJSONObject;
  N: TACBrNFe;
  Doc, Amb, Ref, Id, Existing: string;
  JobId: Int64;
begin
  B := Req.JSON;
  if (B = nil) or (JObj(B, 'infNFe') = nil) then
    raise ApiError(400, 'validacao', 'Informe infNFe.');
  Doc := EmitDoc(JObj(B, 'infNFe'));
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc);
  Amb := ResolveAmbiente(JStr(B, 'ambiente'), Doc, 'nfe');
  Ref := Trim(JStr(B, 'referencia'));
  Existing := ReferenciaExistente(Doc, Ref);
  if Existing <> '' then
  begin
    SendNFe(Res, Existing);
    Exit;
  end;
  CompleteInfNFe(JObj(B, 'infNFe'), Doc, Amb);
  N := NewNFe(Doc, Amb);
  try
    LoadPedido(N, B, True);
    if Db.QueryInt('SELECT count(*) FROM nfe WHERE chave = ? AND status IN (''pendente'', ''autorizado'', ''cancelado'', ''denegado'')',
      [OnlyDigits(N.NotasFiscais[0].NFe.infNFe.ID)]) > 0 then
      raise ApiError(409, 'nfe_duplicada', 'Já existe uma NF-e com a chave ' + OnlyDigits(N.NotasFiscais[0].NFe.infNFe.ID) + '.');
    try
      Id := InsertNFe(N, 0, Doc, Amb, Ref, '', B);
    except
      on E: EDbError do
      begin
        // corrida com a mesma referência
        Existing := ReferenciaExistente(Doc, Ref);
        if Existing = '' then raise;
        SendNFe(Res, Existing);
        Exit;
      end;
    end;
  finally
    N.Free;
  end;
  LogInfo('nfe recebida', ['id', Id, 'cpf_cnpj', Doc, 'ambiente', Amb, 'client_id', Req.ClientId]);
  JobId := EnqueueJob('nfe.emitir', Id, Doc);
  WaitJob(JobId, Config.SyncWaitMs);
  SendNFe(Res, Id);
end;

procedure HandleListar(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where: string;
  Doc, Ref, Amb, Chave, Serie: string;
  Rows, Items: TJSONArray;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  if Doc = '' then
    raise ApiError(400, 'validacao', 'Informe cpf_cnpj.');
  Ref := Req.Q('referencia');
  Amb := Req.Q('ambiente');
  Chave := OnlyDigits(Req.Q('chave'));
  Serie := Req.Q('serie');
  Where := ' WHERE cpf_cnpj = ? AND (? = '''' OR referencia = ?) AND (? = '''' OR ambiente = ?)' +
    ' AND (? = '''' OR chave = ?) AND (? = '''' OR serie = ?) AND lote_id IS NULL';
  Total := Db.QueryInt('SELECT count(*) FROM nfe' + Where, [Doc, Ref, Ref, Amb, Amb, Chave, Chave, Serie, StrToIntDef(Serie, -1)]);
  Rows := Db.Query('SELECT * FROM nfe' + Where + ' ORDER BY created_at DESC LIMIT ? OFFSET ?',
    [Doc, Ref, Ref, Amb, Amb, Chave, Chave, Serie, StrToIntDef(Serie, -1), Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(DfeJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure HandleConsultar(Req: THttpRequest; Res: THttpResponse);
begin
  SendNFe(Res, Req.Param('id'));
end;

{ ---------- lotes ---------- }

function LoteJSON(Row: TJSONObject): TJSONObject;
var
  Docs, Rows: TJSONArray;
  I: Integer;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['status'] := JStr(Row, 'status');
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  JSetNullableStr(Result, 'referencia', JStr(Row, 'referencia'));
  JSetNullableStr(Result, 'id_lote', JStr(Row, 'id_lote'));
  if JStr(Row, 'recibo') <> '' then
    Result.Add('recibo', ParseJSONObject(JStr(Row, 'recibo')))
  else
    Result.Add('recibo', TJSONNull.Create);
  Docs := TJSONArray.Create;
  Result.Add('documentos', Docs);
  Rows := Db.Query('SELECT * FROM nfe WHERE lote_id = ? ORDER BY created_at', [JStr(Row, 'id')]);
  try
    for I := 0 to Rows.Count - 1 do
      Docs.Add(DfeJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
end;

procedure SendLote(Res: THttpResponse; const Id: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM lotes WHERE id = ? AND tipo = ''nfe''', [Id]);
  if Row = nil then
    raise ApiError(404, 'lote_nao_encontrado', 'Lote não encontrado: ' + Id);
  try
    Res.SendJSON(LoteJSON(Row));
  finally
    Row.Free;
  end;
end;

procedure HandleEmitirLote(Req: THttpRequest; Res: THttpResponse);
var
  B, Doc_: TJSONObject;
  Docs: TJSONArray;
  N: TACBrNFe;
  Doc, D2, Amb, Ref, LoteId, Existing: string;
  I: Integer;
  JobId: Int64;
begin
  B := Req.JSON;
  Docs := JArr(B, 'documentos');
  if (Docs = nil) or (Docs.Count = 0) or (Docs.Count > 50) then
    raise ApiError(400, 'validacao', 'Informe de 1 a 50 documentos.');
  if JStr(B, 'id_lote') = '' then
    raise ApiError(400, 'validacao', 'Informe id_lote.');
  Doc := '';
  for I := 0 to Docs.Count - 1 do
  begin
    if not (Docs.Items[I] is TJSONObject) or (JObj(TJSONObject(Docs.Items[I]), 'infNFe') = nil) then
      raise ApiError(400, 'validacao', Format('documentos[%d]: informe infNFe.', [I]));
    D2 := EmitDoc(JObj(TJSONObject(Docs.Items[I]), 'infNFe'));
    if (Doc <> '') and (D2 <> Doc) then
      raise ApiError(400, 'validacao', 'Todos os documentos do lote devem ser do mesmo emitente.');
    Doc := D2;
  end;
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc);
  Amb := ResolveAmbiente(JStr(B, 'ambiente'), Doc, 'nfe');
  Ref := Trim(JStr(B, 'referencia'));
  if Ref <> '' then
  begin
    Existing := Db.QueryValue('SELECT id FROM lotes WHERE tipo = ''nfe'' AND cpf_cnpj = ? AND referencia = ?', [Doc, Ref], '');
    if Existing <> '' then
    begin
      SendLote(Res, Existing);
      Exit;
    end;
  end;
  LoteId := NewId('lote');
  N := NewNFe(Doc, Amb);
  try
    Db.BeginTx;
    try
      Db.Exec('INSERT INTO lotes (id, tipo, cpf_cnpj, ambiente, status, referencia, id_lote, created_at, updated_at) ' +
        'VALUES (?, ''nfe'', ?, ?, ''pendente'', NULLIF(?, ''''), ?, ?, ?)',
        [LoteId, Doc, Amb, Ref, JStr(B, 'id_lote'), NowISO, NowISO]);
      for I := 0 to Docs.Count - 1 do
      begin
        Doc_ := TJSONObject(Docs.Items[I]);
        CompleteInfNFe(JObj(Doc_, 'infNFe'), Doc, Amb);
        try
          LoadPedido(N, Doc_, True);
        except
          on E: EApiError do
          begin
            E.Message := Format('documentos[%d]: %s', [I, E.Message]);
            raise;
          end;
        end;
        InsertNFe(N, 0, Doc, Amb, Trim(JStr(Doc_, 'referencia')), LoteId, Doc_);
      end;
      Db.Commit;
    except
      Db.Rollback;
      raise;
    end;
  finally
    N.Free;
  end;
  JobId := EnqueueJob('nfe.lote', LoteId, Doc);
  WaitJob(JobId, Config.SyncWaitMs);
  SendLote(Res, LoteId);
end;

procedure HandleListarLotes(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where, Doc, Ref, Amb: string;
  Rows, Items: TJSONArray;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  if Doc = '' then
    raise ApiError(400, 'validacao', 'Informe cpf_cnpj.');
  Ref := Req.Q('referencia');
  Amb := Req.Q('ambiente');
  Where := ' WHERE tipo = ''nfe'' AND cpf_cnpj = ? AND (? = '''' OR referencia = ?) AND (? = '''' OR ambiente = ?)';
  Total := Db.QueryInt('SELECT count(*) FROM lotes' + Where, [Doc, Ref, Ref, Amb, Amb]);
  Rows := Db.Query('SELECT * FROM lotes' + Where + ' ORDER BY created_at DESC LIMIT ? OFFSET ?',
    [Doc, Ref, Ref, Amb, Amb, Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(LoteJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure HandleConsultarLote(Req: THttpRequest; Res: THttpResponse);
begin
  SendLote(Res, Req.Param('id'));
end;

{ ---------- XML e PDF ---------- }

function NFeXmlAutorizado(const Id: string): RawByteString;
var
  Row: TJSONObject;
begin
  Row := GetNFeRow(Id);
  try
    if JStr(Row, 'xml_protocolo') = '' then
      raise ApiError(404, 'xml_indisponivel', 'A NF-e não tem XML autorizado (status ' + JStr(Row, 'status') + ').');
    Result := WithDecl(JStr(Row, 'xml_nota'));
  finally
    Row.Free;
  end;
end;

procedure HandleXml(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(NFeXmlAutorizado(Req.Param('id')), 'application/xml');
end;

procedure HandleXmlNota(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
  X: string;
begin
  Row := GetNFeRow(Req.Param('id'));
  try
    X := TagXML(JStr(Row, 'xml_nota'), 'NFe');
    if X = '' then
      raise ApiError(404, 'xml_indisponivel', 'XML da nota indisponível.');
    Res.SendText(WithDecl(X), 'application/xml');
  finally
    Row.Free;
  end;
end;

procedure HandleXmlProtocolo(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFeRow(Req.Param('id'));
  try
    if JStr(Row, 'xml_protocolo') = '' then
      raise ApiError(404, 'xml_indisponivel', 'A NF-e não tem protocolo de autorização.');
    Res.SendText(WithDecl(JStr(Row, 'xml_protocolo')), 'application/xml');
  finally
    Row.Free;
  end;
end;

function NewDanfe(N: TACBrNFe; const CpfCnpj: string; Logo: Boolean; const Rodape: string): TACBrNFeDANFeFPDF;
begin
  Result := TACBrNFeDANFeFPDF.Create(nil);
  Result.MostraPreview := False;
  Result.MostraStatus := False;
  Result.Sistema := Rodape;
  if Logo and (CpfCnpj <> '') then
    Result.Logo := LogoFile(CpfCnpj);
  N.DANFE := Result;
end;

function StreamText(S: TMemoryStream): RawByteString;
begin
  SetLength(Result, S.Size);
  if S.Size > 0 then
    Move(S.Memory^, Result[1], S.Size);
end;

function NFeDanfePDF(const Id: string; Logo: Boolean; const Rodape: string): RawByteString;
var
  Row: TJSONObject;
  N: TACBrNFe;
  D: TACBrNFeDANFeFPDF;
  S: TMemoryStream;
begin
  Row := GetNFeRow(Id);
  N := NewNFeOffline;
  D := nil;
  S := TMemoryStream.Create;
  try
    if not (JStr(Row, 'status') = 'autorizado') and not (JStr(Row, 'status') = 'cancelado') then
      raise ApiError(400, 'pdf_indisponivel', 'O DANFE só existe para NF-e autorizada (status ' + JStr(Row, 'status') + ').');
    D := NewDanfe(N, JStr(Row, 'cpf_cnpj'), Logo, Rodape);
    D.Cancelada := JStr(Row, 'status') = 'cancelado';
    N.NotasFiscais.LoadFromString(JStr(Row, 'xml_nota'));
    N.NotasFiscais.ImprimirPDF(S);
    Result := StreamText(S);
  finally
    S.Free;
    N.DANFE := nil;
    D.Free;
    N.Free;
    Row.Free;
  end;
end;

procedure HandlePdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(NFeDanfePDF(Req.Param('id'), Req.QBool('logotipo', True), Req.Q('mensagem_rodape')), 'application/pdf');
end;

procedure HandlePreviaXml(Req: THttpRequest; Res: THttpResponse);
var
  B: TJSONObject;
  N: TACBrNFe;
  Doc: string;
begin
  B := Req.JSON;
  if (B = nil) or (JObj(B, 'infNFe') = nil) then
    raise ApiError(400, 'validacao', 'Informe infNFe.');
  Doc := EmitDoc(JObj(B, 'infNFe'));
  if EmpresaExists(Doc) then
    CompleteInfNFe(JObj(B, 'infNFe'), Doc, ResolveAmbiente(JStr(B, 'ambiente'), Doc, 'nfe'));
  N := NewNFeOffline;
  try
    LoadPedido(N, B, False);
    Res.SendText(WithDecl(N.NotasFiscais[0].XMLOriginal), 'application/xml');
  finally
    N.Free;
  end;
end;

procedure HandlePreviaPdf(Req: THttpRequest; Res: THttpResponse);
var
  B: TJSONObject;
  N: TACBrNFe;
  D: TACBrNFeDANFeFPDF;
  S: TMemoryStream;
  Doc: string;
begin
  B := Req.JSON;
  if (B = nil) or (JObj(B, 'infNFe') = nil) then
    raise ApiError(400, 'validacao', 'Informe infNFe.');
  Doc := EmitDoc(JObj(B, 'infNFe'));
  if EmpresaExists(Doc) then
    CompleteInfNFe(JObj(B, 'infNFe'), Doc, ResolveAmbiente(JStr(B, 'ambiente'), Doc, 'nfe'))
  else
    Doc := '';
  N := NewNFeOffline;
  D := nil;
  S := TMemoryStream.Create;
  try
    LoadPedido(N, B, False);
    D := NewDanfe(N, Doc, Req.QBool('logotipo', True), Req.Q('mensagem_rodape'));
    N.NotasFiscais.ImprimirPDF(S);
    Res.SendText(StreamText(S), 'application/pdf');
  finally
    S.Free;
    N.DANFE := nil;
    D.Free;
    N.Free;
  end;
end;

{ ---------- cancelamento, carta de correção ---------- }

function CreateEvento(NFeRow: TJSONObject; const Cat, Tipo: string; Seq: Integer; Dados: TJSONObject): string;
begin
  Result := NewId('evt');
  Db.Exec('INSERT INTO nfe_eventos (id, nfe_id, cpf_cnpj, categoria, tipo_evento, ambiente, status, chave_acesso, ' +
    'numero_sequencial, data_evento, codigo_status, codigo_mensagem, dados, created_at, updated_at) ' +
    'VALUES (?, ?, ?, ?, ?, ?, ''pendente'', ?, ?, ?, 0, 0, ?, ?, ?)',
    [Result, JStr(NFeRow, 'id'), JStr(NFeRow, 'cpf_cnpj'), Cat, Tipo, JStr(NFeRow, 'ambiente'),
     JStr(NFeRow, 'chave'), Seq, NowISO, Dados.AsJSON, NowISO, NowISO]);
end;

procedure HandleCancelar(Req: THttpRequest; Res: THttpResponse);
var
  Row, B, D, A: TJSONObject;
  Just, EvtId, Existing: string;
  JobId: Int64;
begin
  Row := GetNFeRow(Req.Param('id'));
  D := TJSONObject.Create;
  try
    if JStr(Row, 'status') = 'cancelado' then
    begin
      Existing := Db.QueryValue('SELECT id FROM nfe_eventos WHERE nfe_id = ? AND categoria = ''cancelamento'' AND status = ''registrado'' ORDER BY created_at DESC LIMIT 1',
        [JStr(Row, 'id')], '');
      if Existing <> '' then
      begin
        SendEvento(Res, Existing);
        Exit;
      end;
    end;
    if JStr(Row, 'status') <> 'autorizado' then
      raise ApiError(400, 'nfe_nao_autorizada', 'Só NF-e autorizada pode ser cancelada (status ' + JStr(Row, 'status') + ').');
    Existing := Db.QueryValue('SELECT id FROM nfe_eventos WHERE nfe_id = ? AND categoria = ''cancelamento'' AND status = ''pendente''',
      [JStr(Row, 'id')], '');
    if Existing <> '' then
    begin
      SendEvento(Res, Existing);
      Exit;
    end;
    B := Req.JSON;
    Just := Trim(JStr(B, 'justificativa'));
    if Just = '' then Just := 'Cancelamento solicitado pelo emitente da nota fiscal.';
    if (Length(Just) < 15) or (Length(Just) > 255) then
      raise ApiError(400, 'validacao', 'A justificativa deve ter de 15 a 255 caracteres.');
    D.Strings['justificativa'] := Just;
    A := ParseJSONObject(JStr(Row, 'autorizacao', '{}'));
    try
      D.Strings['nProt'] := JStr(A, 'numero_protocolo');
    finally
      A.Free;
    end;
    EvtId := CreateEvento(Row, 'cancelamento', TipoCancelamento, 1, D);
    JobId := EnqueueJob('nfe.evento', EvtId, JStr(Row, 'cpf_cnpj'));
  finally
    D.Free;
    Row.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  SendEvento(Res, EvtId);
end;

procedure HandleCartaCorrecao(Req: THttpRequest; Res: THttpResponse);
var
  Row, B, D: TJSONObject;
  Corr, EvtId: string;
  Seq: Integer;
  JobId: Int64;
begin
  Row := GetNFeRow(Req.Param('id'));
  D := TJSONObject.Create;
  try
    if JStr(Row, 'status') <> 'autorizado' then
      raise ApiError(400, 'nfe_nao_autorizada', 'Só NF-e autorizada aceita carta de correção (status ' + JStr(Row, 'status') + ').');
    if Db.QueryInt('SELECT count(*) FROM nfe_eventos WHERE nfe_id = ? AND categoria = ''carta-correcao'' AND status = ''pendente''',
      [JStr(Row, 'id')]) > 0 then
      raise ApiError(409, 'evento_pendente', 'Já há uma carta de correção pendente para esta NF-e.');
    B := Req.JSON;
    Corr := Trim(JStr(B, 'correcao'));
    if (Length(Corr) < 15) or (Length(Corr) > 1000) then
      raise ApiError(400, 'validacao', 'A correção deve ter de 15 a 1000 caracteres.');
    Seq := Db.QueryInt('SELECT coalesce(max(numero_sequencial), 0) FROM nfe_eventos WHERE nfe_id = ? AND categoria = ''carta-correcao'' AND status = ''registrado''',
      [JStr(Row, 'id')]) + 1;
    if Seq > 20 then
      raise ApiError(400, 'limite_cce', 'A NF-e já tem 20 cartas de correção.');
    D.Strings['correcao'] := Corr;
    EvtId := CreateEvento(Row, 'carta-correcao', TipoCCe, Seq, D);
    JobId := EnqueueJob('nfe.evento', EvtId, JStr(Row, 'cpf_cnpj'));
  finally
    D.Free;
    Row.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  SendEvento(Res, EvtId);
end;

function LastEventoId(const NFeId, Cat: string): string;
begin
  Result := Db.QueryValue('SELECT id FROM nfe_eventos WHERE nfe_id = ? AND categoria = ? ORDER BY created_at DESC LIMIT 1',
    [NFeId, Cat], '');
  if Result = '' then
    raise ApiError(404, 'evento_nao_encontrado', 'A NF-e não tem ' + Cat + '.');
end;

procedure HandleGetCancelamento(Req: THttpRequest; Res: THttpResponse);
begin
  SendEvento(Res, LastEventoId(Req.Param('id'), 'cancelamento'));
end;

procedure HandleGetCartaCorrecao(Req: THttpRequest; Res: THttpResponse);
begin
  SendEvento(Res, LastEventoId(Req.Param('id'), 'carta-correcao'));
end;

function EventoXml(const EvtId: string): RawByteString;
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT xml, status FROM nfe_eventos WHERE id = ?', [EvtId]);
  if Row = nil then
    raise ApiError(404, 'evento_nao_encontrado', 'Evento não encontrado: ' + EvtId);
  try
    if JStr(Row, 'xml') = '' then
      raise ApiError(404, 'xml_indisponivel', 'O evento não tem XML (status ' + JStr(Row, 'status') + ').');
    Result := WithDecl(JStr(Row, 'xml'));
  finally
    Row.Free;
  end;
end;

function EventoPdf(const EvtId: string): RawByteString;
var
  Row, NRow: TJSONObject;
  N: TACBrNFe;
  D: TACBrNFeDANFeFPDF;
  S: TMemoryStream;
begin
  Row := Db.QueryOne('SELECT * FROM nfe_eventos WHERE id = ?', [EvtId]);
  if Row = nil then
    raise ApiError(404, 'evento_nao_encontrado', 'Evento não encontrado: ' + EvtId);
  NRow := nil;
  N := NewNFeOffline;
  D := nil;
  S := TMemoryStream.Create;
  try
    if JStr(Row, 'xml') = '' then
      raise ApiError(404, 'pdf_indisponivel', 'O evento não foi registrado (status ' + JStr(Row, 'status') + ').');
    D := NewDanfe(N, JStr(Row, 'cpf_cnpj'), True, '');
    if JStr(Row, 'categoria') = 'inutilizacao' then
    begin
      N.InutNFe.LerXMLFromString(JStr(Row, 'xml'));
      D.ImprimirINUTILIZACAOPDF(S);
    end
    else
    begin
      if JStr(Row, 'nfe_id') <> '' then
        NRow := Db.QueryOne('SELECT xml_nota FROM nfe WHERE id = ?', [JStr(Row, 'nfe_id')]);
      if (NRow <> nil) and (JStr(NRow, 'xml_nota') <> '') then
        N.NotasFiscais.LoadFromString(JStr(NRow, 'xml_nota'));
      N.EventoNFe.LerXMLFromString(JStr(Row, 'xml'));
      if N.NotasFiscais.Count > 0 then
        D.ImprimirEVENTOPDF(S, N.NotasFiscais[0].NFe)
      else
        D.ImprimirEVENTOPDF(S);
    end;
    Result := StreamText(S);
  finally
    S.Free;
    N.DANFE := nil;
    D.Free;
    N.Free;
    NRow.Free;
    Row.Free;
  end;
end;

procedure HandleCancelamentoXml(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoXml(LastEventoId(Req.Param('id'), 'cancelamento')), 'application/xml');
end;

procedure HandleCancelamentoPdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoPdf(LastEventoId(Req.Param('id'), 'cancelamento')), 'application/pdf');
end;

procedure HandleCartaCorrecaoXml(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoXml(LastEventoId(Req.Param('id'), 'carta-correcao')), 'application/xml');
end;

procedure HandleCartaCorrecaoPdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoPdf(LastEventoId(Req.Param('id'), 'carta-correcao')), 'application/pdf');
end;

{ ---------- eventos ---------- }

procedure HandleListarEventos(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  DfeId: string;
  Rows, Items: TJSONArray;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  DfeId := Req.Param('id');
  if DfeId = '' then DfeId := Req.Q('dfe_id');
  if DfeId = '' then
    raise ApiError(400, 'validacao', 'Informe dfe_id.');
  Total := Db.QueryInt('SELECT count(*) FROM nfe_eventos WHERE nfe_id = ?', [DfeId]);
  Rows := Db.Query('SELECT * FROM nfe_eventos WHERE nfe_id = ? ORDER BY created_at LIMIT ? OFFSET ?',
    [DfeId, Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(EventoJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure HandleGetEvento(Req: THttpRequest; Res: THttpResponse);
begin
  SendEvento(Res, Req.Param('id'));
end;

procedure HandleEventoXml(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoXml(Req.Param('id')), 'application/xml');
end;

procedure HandleEventoPdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(EventoPdf(Req.Param('id')), 'application/pdf');
end;

procedure HandlePostEvento(Req: THttpRequest; Res: THttpResponse);
begin
  // Os eventos da reforma tributária (112xxx) e de entrega ainda não estão aqui:
  // cancelamento e carta de correção têm endpoints próprios.
  raise ApiError(501, 'nao_implementado',
    'Evento genérico ainda não suportado; use /nfe/{id}/cancelamento ou /nfe/{id}/carta-correcao.');
end;

{ ---------- inutilização ---------- }

procedure HandleInutilizar(Req: THttpRequest; Res: THttpResponse);
var
  B, D: TJSONObject;
  Cnpj, Amb, Just, EvtId: string;
  Ano, Serie, NIni, NFim: Int64;
  JobId: Int64;
begin
  B := Req.JSON;
  if B = nil then
    raise ApiError(400, 'validacao', 'Corpo JSON obrigatório.');
  Cnpj := NormalizeDoc(JStr(B, 'cnpj'));
  if not EmpresaExists(Cnpj) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Cnpj);
  Amb := ResolveAmbiente(JStr(B, 'ambiente'), Cnpj, 'nfe');
  Ano := JInt(B, 'ano');
  if Ano < 100 then Ano := 2000 + Ano;
  Serie := JInt(B, 'serie');
  NIni := JInt(B, 'numero_inicial');
  NFim := JInt(B, 'numero_final');
  Just := Trim(JStr(B, 'justificativa'));
  if (NIni <= 0) or (NFim < NIni) then
    raise ApiError(400, 'validacao', 'Faixa de numeração inválida.');
  if (Length(Just) < 15) or (Length(Just) > 255) then
    raise ApiError(400, 'validacao', 'A justificativa deve ter de 15 a 255 caracteres.');
  D := TJSONObject.Create;
  try
    D.Strings['cnpj'] := Cnpj;
    D.Integers['ano'] := Ano;
    D.Integers['modelo'] := 55;
    D.Integers['serie'] := Serie;
    D.Integers['numero_inicial'] := NIni;
    D.Integers['numero_final'] := NFim;
    D.Strings['justificativa'] := Just;
    EvtId := NewId('inu');
    Db.Exec('INSERT INTO nfe_eventos (id, nfe_id, cpf_cnpj, categoria, tipo_evento, ambiente, status, ' +
      'data_evento, codigo_status, codigo_mensagem, dados, created_at, updated_at) ' +
      'VALUES (?, NULL, ?, ''inutilizacao'', ?, ?, ''pendente'', ?, 0, 0, ?, ?, ?)',
      [EvtId, Cnpj, TipoInutilizacao, Amb, NowISO, D.AsJSON, NowISO, NowISO]);
    JobId := EnqueueJob('nfe.inutilizacao', EvtId, Cnpj);
  finally
    D.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  SendEvento(Res, EvtId);
end;

procedure HandleGetInutilizacao(Req: THttpRequest; Res: THttpResponse);
begin
  SendEvento(Res, Req.Param('id'));
end;

{ ---------- consultas diretas à SEFAZ ---------- }

procedure HandleSefazStatus(Req: THttpRequest; Res: THttpResponse);
var
  Doc, UF, Amb: string;
  N: TACBrNFe;
  R: TJSONObject;
begin
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  if Doc = '' then
    raise ApiError(400, 'validacao', 'Informe cpf_cnpj (a consulta usa o certificado da empresa).');
  UF := UpperCase(Req.Q('autorizador'));
  if (UF <> '') and (Length(UF) <> 2) then
    UF := ''; // autorizadores virtuais (SVRS, AN...): usa a UF da empresa
  Amb := ResolveAmbiente(Req.Q('ambiente'), Doc, 'nfe');
  N := NewNFe(Doc, Amb, UF);
  try
    try
      N.WebServices.StatusServico.Executar;
    except
      on E: Exception do
        if N.WebServices.StatusServico.cStat = 0 then
          raise ApiError(502, 'sefaz_indisponivel', 'Falha na comunicação com a SEFAZ: ' + E.Message);
    end;
    R := TJSONObject.Create;
    R.Strings['autorizador'] := IfThen(Req.Q('autorizador') <> '', UpperCase(Req.Q('autorizador')), N.Configuracoes.WebServices.UF);
    R.Strings['ambiente'] := Amb;
    R.Strings['data_hora_consulta'] := NowISO;
    R.Integers['codigo_status'] := N.WebServices.StatusServico.cStat;
    R.Strings['motivo_status'] := N.WebServices.StatusServico.xMotivo;
    R.Integers['tempo_medio_resposta'] := N.WebServices.StatusServico.TMed;
    if N.WebServices.StatusServico.dhRetorno > 0 then
      R.Strings['data_hora_retorno'] := DateTimeToISO(N.WebServices.StatusServico.dhRetorno)
    else
      R.Add('data_hora_retorno', TJSONNull.Create);
    Res.SendJSON(R);
  finally
    N.Free;
  end;
end;

procedure HandleCadastroContribuinte(Req: THttpRequest; Res: THttpResponse);
var
  Doc, UF, Arg, Documento: string;
  N: TACBrNFe;
  R, C, E: TJSONObject;
  L: TJSONArray;
  I: Integer;
begin
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  UF := UpperCase(Req.Q('uf'));
  Arg := LowerCase(Req.Q('argumento'));
  Documento := NormalizeDoc(Req.Q('documento'));
  if (Doc = '') or (UF = '') or (Documento = '') then
    raise ApiError(400, 'validacao', 'Informe cpf_cnpj, uf, argumento (cnpj, cpf ou ie) e documento.');
  N := NewNFe(Doc, 'producao', UF);
  try
    with N.WebServices.ConsultaCadastro do
    begin
      Clear;
      UF := Req.Q('uf');
      if Arg = 'ie' then IE := Documento
      else if Arg = 'cpf' then CPF := Documento
      else CNPJ := Documento;
      try
        Executar;
      except
        on X: Exception do
          if cStat = 0 then
            raise ApiError(502, 'sefaz_indisponivel', 'Falha na comunicação com a SEFAZ: ' + X.Message);
      end;
      R := TJSONObject.Create;
      R.Integers['codigo_status'] := cStat;
      R.Strings['motivo_status'] := xMotivo;
      R.Strings['uf'] := UpperCase(Req.Q('uf'));
      JSetNullableStr(R, 'ie', RetConsCad.IE);
      JSetNullableStr(R, 'cnpj', RetConsCad.CNPJ);
      JSetNullableStr(R, 'cpf', RetConsCad.CPF);
      if DhCons > 0 then R.Strings['data_consulta'] := DateTimeToISO(DhCons) else R.Strings['data_consulta'] := NowISO;
      R.Integers['uf_atendimento'] := cUF;
      L := TJSONArray.Create;
      R.Add('informacoes_cadastrais', L);
      for I := 0 to RetConsCad.InfCad.Count - 1 do
        with RetConsCad.InfCad.Items[I] do
        begin
          C := TJSONObject.Create;
          L.Add(C);
          C.Strings['ie'] := IE;
          JSetNullableStr(C, 'cnpj', CNPJ);
          JSetNullableStr(C, 'cpf', CPF);
          C.Strings['uf'] := UF;
          C.Integers['situacao_cadastral'] := cSit;
          C.Integers['indicador_nfe'] := indCredNFe;
          C.Integers['indicador_cte'] := indCredCTe;
          C.Strings['nome_razao_social'] := xNome;
          JSetNullableStr(C, 'nome_fantasia', xFant);
          JSetNullableStr(C, 'regime_apuracao_icms', xRegApur);
          if CNAE > 0 then C.Strings['cnae'] := IntToStr(CNAE);
          if dIniAtiv > 0 then C.Strings['data_inicio_atividade'] := FormatDateTime('yyyy-mm-dd', dIniAtiv);
          if dUltSit > 0 then C.Strings['data_situacao_cadastral'] := FormatDateTime('yyyy-mm-dd', dUltSit);
          if dBaixa > 0 then C.Strings['data_fim_atividade'] := FormatDateTime('yyyy-mm-dd', dBaixa);
          JSetNullableStr(C, 'ie_unica', IEUnica);
          JSetNullableStr(C, 'ie_atual', IEAtual);
          E := TJSONObject.Create;
          C.Add('endereco', E);
          E.Strings['logradouro'] := xLgr;
          E.Strings['numero'] := nro;
          JSetNullableStr(E, 'complemento', xCpl);
          E.Strings['bairro'] := xBairro;
          E.Strings['codigo_municipio'] := IntToStr(cMun);
          E.Strings['nome_municipio'] := xMun;
          E.Strings['uf'] := UF;
          JSetNullableStr(E, 'cep', CEP);
        end;
    end;
    Res.SendJSON(R);
  finally
    N.Free;
  end;
end;

procedure HandleSincronizar(Req: THttpRequest; Res: THttpResponse);
var
  Row, R: TJSONObject;
  N: TACBrNFe;
  CStat: Integer;
  Status: string;
begin
  Row := GetNFeRow(Req.Param('id'));
  N := nil;
  R := TJSONObject.Create;
  try
    R.Strings['chave'] := JStr(Row, 'chave');
    try
      N := NewNFe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'));
      N.NotasFiscais.LoadFromString(JStr(Row, 'xml_nota'));
      N.WebServices.Consulta.NFeChave := JStr(Row, 'chave');
      try
        N.WebServices.Consulta.Executar;
      except
        on X: Exception do
          if N.WebServices.Consulta.cStat = 0 then raise;
      end;
      CStat := N.WebServices.Consulta.cStat;
      R.Strings['status'] := 'sincronizado';
      R.Integers['codigo_status'] := CStat;
      R.Strings['motivo_status'] := N.WebServices.Consulta.XMotivo;
      if N.WebServices.Consulta.DhRecbto > 0 then
        R.Strings['data_recebimento'] := DateTimeToISO(N.WebServices.Consulta.DhRecbto)
      else
        R.Add('data_recebimento', TJSONNull.Create);
      Status := JStr(Row, 'status');
      if (IntIn(CStat, [100, 150, 110, 205, 301, 302, 303])) and AnsiMatchStr(Status, ['pendente', 'erro', 'rejeitado']) then
        SaveNFeResult(N, 0, JStr(Row, 'id'), CStat, N.WebServices.Consulta.XMotivo)
      else if (IntIn(CStat, [101, 151, 155])) and (Status <> 'cancelado') then
        Db.Exec('UPDATE nfe SET status = ''cancelado'', updated_at = ? WHERE id = ?', [NowISO, JStr(Row, 'id')]);
    except
      on E: EApiError do raise;
      on E: Exception do
      begin
        R.Strings['status'] := 'erro';
        R.Integers['codigo_status'] := 0;
        R.Strings['motivo_status'] := E.Message;
      end;
    end;
    Res.SendJSON(R);
    R := nil;
  finally
    R.Free;
    N.Free;
    Row.Free;
  end;
end;

{ ---------- e-mail ---------- }

procedure BuildEmail(const DocId: string; Opts: TJSONObject; out Assunto, Corpo: string;
  out Anexos: TMailAttachments);
var
  Row, Emp: TJSONObject;
  Nome: string;
begin
  Row := GetNFeRow(DocId);
  try
    Emp := GetEmpresa(JStr(Row, 'cpf_cnpj'));
    try
      Nome := JStr(Emp, 'nome_razao_social');
    finally
      Emp.Free;
    end;
    Assunto := Format('NF-e nº %d - %s', [JInt(Row, 'numero'), Nome]);
    Corpo := Format('Olá,'#10#10'Segue a Nota Fiscal Eletrônica nº %d, série %d, emitida por %s.'#10 +
      'Chave de acesso: %s'#10#10'O XML e o DANFE estão anexos.'#10,
      [JInt(Row, 'numero'), JInt(Row, 'serie'), Nome, JStr(Row, 'chave')]);
    SetLength(Anexos, 2);
    Anexos[0].FileName := JStr(Row, 'chave') + '-nfe.xml';
    Anexos[0].Data := NFeXmlAutorizado(DocId);
    Anexos[1].FileName := JStr(Row, 'chave') + '.pdf';
    Anexos[1].Data := NFeDanfePDF(DocId, JBool(Opts, 'logotipo', True), JStr(Opts, 'mensagem_rodape'));
  finally
    Row.Free;
  end;
end;

procedure HandleEmail(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFeRow(Req.Param('id'));
  try
    if JStr(Row, 'status') <> 'autorizado' then
      raise ApiError(400, 'nfe_nao_autorizada', 'Só NF-e autorizada pode ser enviada por e-mail.');
    Res.SendJSON(QueueEmail('nfe', JStr(Row, 'id'), JStr(Row, 'cpf_cnpj'), Req.JSON, JStr(Row, 'dest_email'),
      Req.QBool('logotipo', True), Req.Q('mensagem_rodape')));
  finally
    Row.Free;
  end;
end;

procedure RegisterNFeRoutes;
begin
  RegisterJobKind('nfe.emitir', @JobEmitir, MaxAttempts);
  RegisterJobKind('nfe.lote', @JobLote, MaxAttempts);
  RegisterJobKind('nfe.evento', @JobEvento, MaxAttempts);
  RegisterJobKind('nfe.inutilizacao', @JobInutilizacao, MaxAttempts);
  RegisterEmailBuilder('nfe', @BuildEmail);

  Router.Add('GET', '/nfe', @HandleListar, 'nfe');
  Router.Add('POST', '/nfe', @HandleEmitir, 'nfe');
  Router.Add('GET', '/nfe/cadastro-contribuinte', @HandleCadastroContribuinte, 'nfe');
  Router.Add('GET', '/nfe/eventos', @HandleListarEventos, 'nfe');
  Router.Add('GET', '/nfe/eventos/{id}', @HandleGetEvento, 'nfe');
  Router.Add('GET', '/nfe/eventos/{id}/pdf', @HandleEventoPdf, 'nfe');
  Router.Add('GET', '/nfe/eventos/{id}/xml', @HandleEventoXml, 'nfe');
  Router.Add('POST', '/nfe/inutilizacoes', @HandleInutilizar, 'nfe');
  Router.Add('GET', '/nfe/inutilizacoes/{id}', @HandleGetInutilizacao, 'nfe');
  Router.Add('GET', '/nfe/inutilizacoes/{id}/pdf', @HandleEventoPdf, 'nfe');
  Router.Add('GET', '/nfe/inutilizacoes/{id}/xml', @HandleEventoXml, 'nfe');
  Router.Add('GET', '/nfe/lotes', @HandleListarLotes, 'nfe');
  Router.Add('POST', '/nfe/lotes', @HandleEmitirLote, 'nfe');
  Router.Add('GET', '/nfe/lotes/{id}', @HandleConsultarLote, 'nfe');
  Router.Add('POST', '/nfe/previa/pdf', @HandlePreviaPdf, 'nfe');
  Router.Add('POST', '/nfe/previa/xml', @HandlePreviaXml, 'nfe');
  Router.Add('GET', '/nfe/sefaz/status', @HandleSefazStatus, 'nfe');
  Router.Add('GET', '/nfe/{id}', @HandleConsultar, 'nfe');
  Router.Add('GET', '/nfe/{id}/cancelamento', @HandleGetCancelamento, 'nfe');
  Router.Add('POST', '/nfe/{id}/cancelamento', @HandleCancelar, 'nfe');
  Router.Add('GET', '/nfe/{id}/cancelamento/pdf', @HandleCancelamentoPdf, 'nfe');
  Router.Add('GET', '/nfe/{id}/cancelamento/xml', @HandleCancelamentoXml, 'nfe');
  Router.Add('GET', '/nfe/{id}/carta-correcao', @HandleGetCartaCorrecao, 'nfe');
  Router.Add('POST', '/nfe/{id}/carta-correcao', @HandleCartaCorrecao, 'nfe');
  Router.Add('GET', '/nfe/{id}/carta-correcao/pdf', @HandleCartaCorrecaoPdf, 'nfe');
  Router.Add('GET', '/nfe/{id}/carta-correcao/xml', @HandleCartaCorrecaoXml, 'nfe');
  Router.Add('POST', '/nfe/{id}/email', @HandleEmail, 'nfe');
  Router.Add('GET', '/nfe/{id}/eventos', @HandleListarEventos, 'nfe');
  Router.Add('POST', '/nfe/{id}/eventos', @HandlePostEvento, 'nfe');
  Router.Add('GET', '/nfe/{id}/pdf', @HandlePdf, 'nfe');
  Router.Add('POST', '/nfe/{id}/sincronizar', @HandleSincronizar, 'nfe');
  Router.Add('GET', '/nfe/{id}/xml', @HandleXml, 'nfe');
  Router.Add('GET', '/nfe/{id}/xml/nota', @HandleXmlNota, 'nfe');
  Router.Add('GET', '/nfe/{id}/xml/protocolo', @HandleXmlProtocolo, 'nfe');
end;

end.
