unit DFe.Services;
{ Application services: validation, idempotency, persistence and orchestration of
  the fiscal gateways. HTTP handlers stay thin and only translate exceptions to
  status codes. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, SyncObjs, fpjson,
  DFe.Types, DFe.Config, DFe.Storage, DFe.Log, DFe.Gateway,
  DFe.Gateway.Factory;

type
  TDFeServices = class
  private
    FConfig: TDFeConfig;
    FStore: TDFeStore;
    FNFe: INFeGateway;
    FNFSe: INFSeGateway;
    { Issuing and cancelling are serialized: the service is single-issuer and
      this keeps the idempotency check and document insert atomic. }
    FOperationLock: TCriticalSection;
    function DoIssueNFe(const AXml, AIdempotencyKey, ARequestId: string;
      const ASincrono: Boolean): TIssueResult;
    function DoCancelNFe(const AChave, AJustificativa,
      ARequestId: string): TIssueResult;
    function DoIssueNFSe(const AJson, AIdempotencyKey, ARequestId: string;
      const ASincrono: Boolean): TIssueResult;
    function DoCancelNFSe(const ANumero, ACodigo, AMotivo,
      ARequestId: string): TIssueResult;
    function ParseParty(AObj: TJSONObject; const ADefaultName: string): TDFeParty;
    function ParseAddress(AObj: TJSONObject): TDFeAddress;
    function ParseValues(AObj: TJSONObject): TRpsValues;
    function ParseService(AObj: TJSONObject): TRpsService;
    function ParseRps(const AJson: string): TRpsRequest;
    procedure ValidateRps(var ARps: TRpsRequest);
    function CanonicalRps(const ARps: TRpsRequest): string;
    function ReplayDocument(const ADoc: TDocument): TIssueResult;
    function NewNFeResult(const AXml: string): TIssueResult;
  public
    constructor Create(const AConfig: TDFeConfig; const AStore: TDFeStore);
    destructor Destroy; override;

    function IssueNFe(const AXml, AIdempotencyKey, ARequestId: string;
      const ASincrono: Boolean): TIssueResult;
    function CancelNFe(const AChave, AJustificativa, ARequestId: string): TIssueResult;
    function StatusNFe: TServiceStatus;
    function SignNFe(const AXml: string): string;

    function IssueNFSe(const AJson, AIdempotencyKey, ARequestId: string;
      const ASincrono: Boolean): TIssueResult;
    function CancelNFSe(const ANumero, ACodigo, AMotivo,
      ARequestId: string): TIssueResult;

    function GetDocument(const AKind: TDFeKind; const AChave: string): TDocument;
    function FindDocument(const AKind: TDFeKind; const AChave: string): TDocument;
    function ListDocuments(const AKind, AStatus: string;
      const ALimit, AOffset: Integer): TDocumentArray;
    function GetXml(const AKind: TDFeKind; const AChave, AWhich: string): string;
    function GetEvents(const AKind: TDFeKind; const AChave: string): string;
    function Stats: string;
    function Ping: Boolean;
  end;

implementation

{ ------------------------------------------------------------------ helpers }

function TDFeServices.ParseParty(AObj: TJSONObject;
  const ADefaultName: string): TDFeParty;
var
  Addr: TJSONObject;
begin
  Result.Cnpj := OnlyDigits(JsonGetStr(AObj, 'cnpj', ''));
  Result.Cpf := OnlyDigits(JsonGetStr(AObj, 'cpf', ''));
  Result.Im := JsonGetStr(AObj, 'inscricaoMunicipal', '');
  Result.Name := Trim(JsonGetStr(AObj, 'razaoSocial', ADefaultName));
  Result.TradeName := JsonGetStr(AObj, 'nomeFantasia', '');
  Result.Email := JsonGetStr(AObj, 'email', '');
  Result.Phone := OnlyDigits(JsonGetStr(AObj, 'telefone', ''));
  Addr := JsonGetObj(AObj, 'endereco');
  if Addr <> nil then
    Result.Address := ParseAddress(Addr);
end;

function TDFeServices.ParseAddress(AObj: TJSONObject): TDFeAddress;
begin
  Result.Street := JsonGetStr(AObj, 'logradouro', '');
  Result.Number := JsonGetStr(AObj, 'numero', '');
  Result.Complement := JsonGetStr(AObj, 'complemento', '');
  Result.District := JsonGetStr(AObj, 'bairro', '');
  Result.CityCode := OnlyDigits(JsonGetStr(AObj, 'codigoMunicipio', ''));
  Result.City := JsonGetStr(AObj, 'municipio', '');
  Result.State := UpperCase(JsonGetStr(AObj, 'uf', ''));
  Result.ZipCode := OnlyDigits(JsonGetStr(AObj, 'cep', ''));
  Result.CountryCode := StrToIntDef(OnlyDigits(JsonGetStr(AObj, 'codigoPais', '1058')), 1058);
end;

function TDFeServices.ParseValues(AObj: TJSONObject): TRpsValues;
begin
  Result.Service := JsonGetFloat(AObj, 'servicos',
    JsonGetFloat(AObj, 'valorServicos', 0));
  Result.Deductions := JsonGetFloat(AObj, 'deducoes',
    JsonGetFloat(AObj, 'valorDeducoes', 0));
  Result.Pis := JsonGetFloat(AObj, 'pis', 0);
  Result.Cofins := JsonGetFloat(AObj, 'cofins', 0);
  Result.Inss := JsonGetFloat(AObj, 'inss', 0);
  Result.Ir := JsonGetFloat(AObj, 'ir', 0);
  Result.Csll := JsonGetFloat(AObj, 'csll', 0);
  Result.OtherWithholdings := JsonGetFloat(AObj, 'outrasRetencoes', 0);
  Result.UnconditionalDiscount := JsonGetFloat(AObj, 'descontoIncondicionado', 0);
  Result.ConditionalDiscount := JsonGetFloat(AObj, 'descontoCondicionado', 0);
  Result.IssWithheld := JsonGetBool(AObj, 'issRetido', False);
  Result.IssRate := JsonGetFloat(AObj, 'aliquota',
    JsonGetFloat(AObj, 'aliquotaISS', 0));
end;

function TDFeServices.ParseService(AObj: TJSONObject): TRpsService;
var
  V: TJSONObject;
begin
  Result.ItemListService := Trim(JsonGetStr(AObj, 'itemListaServico', ''));
  Result.Cnae := OnlyDigits(JsonGetStr(AObj, 'codigoCnae', ''));
  Result.MunicipalTaxCode := JsonGetStr(AObj, 'codigoTributacaoMunicipio', '');
  Result.Description := Trim(JsonGetStr(AObj, 'discriminacao', ''));
  Result.CityCode := OnlyDigits(JsonGetStr(AObj, 'codigoMunicipio', ''));
  Result.IncidenceCityCode := OnlyDigits(JsonGetStr(AObj, 'municipioIncidencia',
    JsonGetStr(AObj, 'codigoMunicipioIncidencia', '')));
  Result.IssExigibility := JsonGetStr(AObj, 'exigibilidadeISS', '1');
  V := JsonGetObj(AObj, 'valores');
  if V <> nil then
    Result.Values := ParseValues(V)
  else
    Result.Values := ParseValues(AObj);
end;

function TDFeServices.ParseRps(const AJson: string): TRpsRequest;
var
  Root, O: TJSONObject;
  S: string;
  D: TDateTime;
begin
  Root := ParseJsonObject(AJson);
  try
    Result.Number := OnlyDigits(JsonGetStr(Root, 'numero',
      JsonGetStr(Root, 'numeroRps', '')));
    Result.Series := Trim(JsonGetStr(Root, 'serie', '1'));
    if Result.Series = '' then
      Result.Series := '1';
    Result.RpsType := Trim(JsonGetStr(Root, 'tipo', '1'));
    if Result.RpsType = '' then
      Result.RpsType := '1';

    S := Trim(JsonGetStr(Root, 'dataEmissao', ''));
    if (S <> '') and ParseDateIso(S, D) then
      Result.EmissionDate := FormatDateIso(D)
    else
      Result.EmissionDate := FormatDateIso(Now);

    S := Trim(JsonGetStr(Root, 'competencia', ''));
    if (S <> '') and ParseDateIso(S, D) then
      Result.Competence := FormatDateIso(D)
    else
      Result.Competence := FormatDateTime('yyyy-mm-01', Now);

    Result.NatureOfOperation := Trim(JsonGetStr(Root, 'naturezaOperacao', '1'));
    if Result.NatureOfOperation = '' then
      Result.NatureOfOperation := '1';
    Result.SpecialTaxRegime := Trim(JsonGetStr(Root, 'regimeEspecialTributacao', '0'));
    if Result.SpecialTaxRegime = '' then
      Result.SpecialTaxRegime := '0';
    Result.SimplesNacional := JsonGetBool(Root, 'simplesNacional', False);
    Result.CulturalIncentive := JsonGetBool(Root, 'incentivadorCultural', False);
    Result.Production := JsonGetBool(Root, 'producao', False);
    Result.Lote := OnlyDigits(JsonGetStr(Root, 'lote', ''));
    Result.AdditionalInfo := JsonGetStr(Root, 'informacoesAdicionais',
      JsonGetStr(Root, 'outrasInformacoes', ''));

    O := JsonGetObj(Root, 'prestador');
    if O <> nil then
      Result.Provider := ParseParty(O, FConfig.EmitterName)
    else
    begin
      Result.Provider.Cnpj := FConfig.EmitterCnpj;
      Result.Provider.Im := FConfig.EmitterIm;
      Result.Provider.Name := FConfig.EmitterName;
      Result.Provider.Email := FConfig.EmitterEmail;
    end;
    if Result.Provider.Cnpj = '' then
      Result.Provider.Cnpj := FConfig.EmitterCnpj;
    if Result.Provider.Im = '' then
      Result.Provider.Im := FConfig.EmitterIm;
    if Result.Provider.Name = '' then
      Result.Provider.Name := FConfig.EmitterName;

    O := JsonGetObj(Root, 'tomador');
    if O = nil then
      raise BadRequest('Missing required object "tomador"',
        DetailField('tomador', 'required'));
    Result.Taker := ParseParty(O, '');

    O := JsonGetObj(Root, 'servico');
    if O = nil then
      raise BadRequest('Missing required object "servico"',
        DetailField('servico', 'required'));
    Result.Service := ParseService(O);
  finally
    Root.Free;
  end;
end;

procedure TDFeServices.ValidateRps(var ARps: TRpsRequest);
begin
  if ARps.Number = '' then
    raise Unprocessable('missing_rps_number',
      'The RPS number is required', DetailField('numero', 'required'));

  if not IsValidCnpj(ARps.Provider.Cnpj) then
    raise Unprocessable('invalid_cnpj',
      'The provider CNPJ is missing or invalid', DetailField('prestador.cnpj',
      ARps.Provider.Cnpj));
  if ARps.Provider.Im = '' then
    raise Unprocessable('missing_inscricao_municipal',
      'The provider municipal registration is required',
      DetailField('prestador.inscricaoMunicipal', 'required'));
  if ARps.Provider.Name = '' then
    raise Unprocessable('missing_provider_name',
      'The provider corporate name is required',
      DetailField('prestador.razaoSocial', 'required'));

  if (ARps.Taker.Cnpj = '') and (ARps.Taker.Cpf = '') then
    raise Unprocessable('missing_taker_document',
      'The taker CNPJ or CPF is required', DetailField('tomador', 'required'));
  if (ARps.Taker.Cnpj <> '') and not IsValidCnpj(ARps.Taker.Cnpj) then
    raise Unprocessable('invalid_taker_cnpj',
      'The taker CNPJ is invalid', DetailField('tomador.cnpj', ARps.Taker.Cnpj));
  if (ARps.Taker.Cpf <> '') and not IsValidCpf(ARps.Taker.Cpf) then
    raise Unprocessable('invalid_taker_cpf',
      'The taker CPF is invalid', DetailField('tomador.cpf', ARps.Taker.Cpf));
  if ARps.Taker.Name = '' then
    raise Unprocessable('missing_taker_name',
      'The taker corporate name is required',
      DetailField('tomador.razaoSocial', 'required'));

  if ARps.Service.ItemListService = '' then
    raise Unprocessable('missing_item_lista_servico',
      'The service item list code is required',
      DetailField('servico.itemListaServico', 'required'));
  if ARps.Service.Description = '' then
    raise Unprocessable('missing_discriminacao',
      'The service description is required',
      DetailField('servico.discriminacao', 'required'));
  if ARps.Service.CityCode = '' then
    ARps.Service.CityCode := OnlyDigits(FConfig.NFSeCityCode);
  if Length(ARps.Service.CityCode) <> 7 then
    raise Unprocessable('invalid_city_code',
      'The service city code must have 7 digits',
      DetailField('servico.codigoMunicipio', ARps.Service.CityCode));
  if ARps.Service.Values.Service <= 0 then
    raise Unprocessable('invalid_service_value',
      'The service value must be greater than zero',
      DetailField('servico.valores.servicos', FormatFloat('0.00',
      ARps.Service.Values.Service)));
  if (ARps.Service.Values.IssRate < 0) or (ARps.Service.Values.IssRate > 100) then
    raise Unprocessable('invalid_iss_rate',
      'The ISS rate must be between 0 and 100',
      DetailField('servico.valores.aliquota',
      FormatFloat('0.00', ARps.Service.Values.IssRate)));

  if ARps.Lote = '' then
    ARps.Lote := OnlyDigits(FConfig.NFSeLote);
  if ARps.Lote = '' then
    ARps.Lote := '1';

  if ARps.EmissionDate = '' then
    ARps.EmissionDate := FormatDateIso(Now);
  if ARps.Competence = '' then
    ARps.Competence := FormatDateTime('yyyy-mm-01', Now);
end;

function TDFeServices.CanonicalRps(const ARps: TRpsRequest): string;
begin
  Result :=
    ARps.Number + '|' + ARps.Series + '|' + ARps.RpsType + '|' +
    ARps.EmissionDate + '|' + ARps.Competence + '|' + ARps.NatureOfOperation + '|' +
    ARps.SpecialTaxRegime + '|' + BoolToStr(ARps.SimplesNacional, True) + '|' +
    BoolToStr(ARps.CulturalIncentive, True) + '|' + ARps.Provider.Cnpj + '|' +
    ARps.Provider.Im + '|' + ARps.Taker.Cnpj + '|' + ARps.Taker.Cpf + '|' +
    ARps.Taker.Name + '|' + ARps.Service.ItemListService + '|' +
    ARps.Service.Description + '|' + ARps.Service.CityCode + '|' +
    FormatFloat('0.0000', ARps.Service.Values.Service) + '|' +
    FormatFloat('0.0000', ARps.Service.Values.IssRate) + '|' +
    BoolToStr(ARps.Service.Values.IssWithheld, True);
end;

function TDFeServices.ReplayDocument(const ADoc: TDocument): TIssueResult;
begin
  ResetIssueResult(Result);
  Result.Replayed := True;
  Result.Chave := ADoc.Chave;
  Result.Numero := ADoc.Numero;
  Result.Serie := ADoc.Serie;
  Result.Cnpj := ADoc.Cnpj;
  Result.Status := ADoc.Status;
  Result.CStat := ADoc.CStat;
  Result.XMotivo := ADoc.XMotivo;
  Result.Protocolo := ADoc.Protocolo;
  Result.CodigoVerificacao := ADoc.CodigoVerificacao;
  Result.Link := ADoc.Link;
  Result.Ambiente := ADoc.Ambiente;
  Result.Success := ADoc.Status in [dsAuthorized, dsCancelled];
  Result.XmlSent := FStore.GetXmlSent(ADoc.Id);
  Result.XmlResult := FStore.GetXmlResult(ADoc.Id);
end;

function TDFeServices.NewNFeResult(const AXml: string): TIssueResult;
var
  Key: string;
begin
  ResetIssueResult(Result);
  Result.XmlSent := AXml;
  Result.Ambiente := FConfig.NFeAmbiente;
  Key := ExtractNFeKey(AXml);
  Result.Chave := Key;
  if Length(Key) = 44 then
  begin
    Result.Serie := Copy(Key, 23, 3);
    Result.Numero := Copy(Key, 26, 9);
  end;
  Result.Cnpj := ExtractNFeEmitCnpj(AXml);
end;

{ ---------------------------------------------------------------- lifecycle }

constructor TDFeServices.Create(const AConfig: TDFeConfig;
  const AStore: TDFeStore);
begin
  inherited Create;
  FConfig := AConfig;
  FStore := AStore;
  FOperationLock := TCriticalSection.Create;
  FNFe := CreateNFeGateway(AConfig);
  FNFSe := CreateNFSeGateway(AConfig);
end;

destructor TDFeServices.Destroy;
begin
  FNFSe := nil;
  FNFe := nil;
  FOperationLock.Free;
  inherited Destroy;
end;

{ ---------------------------------------------------------------------- NFe }

function TDFeServices.IssueNFe(const AXml, AIdempotencyKey,
  ARequestId: string; const ASincrono: Boolean): TIssueResult;
begin
  FOperationLock.Enter;
  try
    Result := DoIssueNFe(AXml, AIdempotencyKey, ARequestId, ASincrono);
  finally
    FOperationLock.Leave;
  end;
end;

function TDFeServices.DoIssueNFe(const AXml, AIdempotencyKey,
  ARequestId: string; const ASincrono: Boolean): TIssueResult;
var
  Doc, Existing: TDocument;
  Payload: string;
  EmitCnpj: string;
begin
  if Trim(AXml) = '' then
    raise BadRequest('The NFe XML body is required');

  ResetIssueResult(Result);
  Result := NewNFeResult(AXml);

  if Result.Chave = '' then
    raise Unprocessable('missing_nfe_key',
      'The NFe XML must contain infNFe with Id="NFe<44 digits>"');
  if not IsValidNFeKey(Result.Chave) then
    raise Unprocessable('invalid_nfe_key',
      'The NFe access key has an invalid check digit or format',
      DetailField('chave', Result.Chave));

  EmitCnpj := ExtractNFeEmitCnpj(AXml);
  if EmitCnpj = '' then
    raise Unprocessable('missing_emit_cnpj',
      'The NFe XML must contain an <emit><CNPJ> element');
  if (FConfig.EmitterCnpj <> '') and (EmitCnpj <> FConfig.EmitterCnpj) then
    raise Forbidden('The NFe issuer CNPJ does not match the configured issuer');
  Result.Cnpj := EmitCnpj;

  Payload := HashPayload(AXml);

  ResetDocument(Doc);
  Doc.Kind := dkNFe;
  Doc.Chave := Result.Chave;
  Doc.Numero := Result.Numero;
  Doc.Serie := Result.Serie;
  Doc.Cnpj := Result.Cnpj;
  Doc.Status := dsProcessing;
  Doc.Ambiente := FConfig.NFeAmbiente;
  Doc.Backend := BackendToStr(FConfig.Backend);
  Doc.RequestId := ARequestId;
  Doc.Id := 0;

  if AIdempotencyKey <> '' then
  begin
    Existing := FStore.FindByIdempotency(dkNFe, AIdempotencyKey);
    if Existing.Id > 0 then
    begin
      if (Existing.PayloadHash <> '') and (Existing.PayloadHash <> Payload) then
        raise Conflict('idempotency_conflict',
          'This Idempotency-Key was already used with a different payload',
          DetailField('idempotencyKey', AIdempotencyKey));
      { A processing row can only belong to a previous process: operations are
        serialized in this one. Retry it together with failed documents. }
      if Existing.Status in [dsProcessing, dsError] then
        Doc.Id := Existing.Id
      else
        begin Result := ReplayDocument(Existing); Exit; end;
    end;
  end;

  if Doc.Id = 0 then
  begin
    Existing := FStore.FindByChave(dkNFe, Result.Chave);
    if Existing.Id > 0 then
    begin
      { A processing row can only belong to a previous process: operations are
        serialized in this one. Retry it together with failed documents. }
      if Existing.Status in [dsProcessing, dsError] then
        Doc.Id := Existing.Id
      else
        begin Result := ReplayDocument(Existing); Exit; end;
    end;
  end;

  if Doc.Id > 0 then
    FStore.ResetForRetry(Doc.Id, AXml, Payload, AIdempotencyKey, ARequestId)
  else
    Doc.Id := FStore.InsertDocument(Doc, AXml, Payload, AIdempotencyKey);

  try
    Result := FNFe.Issue(AXml, ASincrono);
    if Result.Cnpj = '' then
      Result.Cnpj := Doc.Cnpj;
    if Result.Chave = '' then
      Result.Chave := Doc.Chave;
    FStore.FinishDocument(Doc.Id, Result.Status, Result.CStat, Result.XMotivo,
      Result.Protocolo, Result.CodigoVerificacao, Result.Link, Result.XmlResult,
      BackendToStr(FConfig.Backend));
    FStore.AddEvent(Doc.Id, 'issue', Result.CStat, Result.XMotivo,
      Result.Protocolo, Result.XmlResult, ARequestId);
  except
    on E: Exception do
    begin
      FStore.MarkError(Doc.Id, E.Message);
      FStore.AddEvent(Doc.Id, 'issue_error', 0, E.Message, '', '',
        ARequestId);
      raise;
    end;
  end;
end;

function TDFeServices.CancelNFe(const AChave, AJustificativa,
  ARequestId: string): TIssueResult;
begin
  FOperationLock.Enter;
  try
    Result := DoCancelNFe(AChave, AJustificativa, ARequestId);
  finally
    FOperationLock.Leave;
  end;
end;

function TDFeServices.DoCancelNFe(const AChave, AJustificativa,
  ARequestId: string): TIssueResult;
var
  Doc: TDocument;
  Xml: string;
begin
  if Length(Trim(AJustificativa)) < 15 then
    raise Unprocessable('invalid_justification',
      'The cancellation justification must have at least 15 characters',
      DetailField('justificativa', 'minLength=15'));

  Doc := FStore.FindByChave(dkNFe, OnlyDigits(AChave));
  if Doc.Id = 0 then
    raise NotFound('NFe ' + AChave);

  if Doc.Status = dsCancelled then
    begin Result := ReplayDocument(Doc); Exit; end;
  if Doc.Status <> dsAuthorized then
    raise Conflict('not_cancellable',
      'Only authorized NF-e documents can be cancelled',
      DetailField('status', DocStatusToStr(Doc.Status)));

  Xml := FStore.GetXmlResult(Doc.Id);
  if Xml = '' then
    Xml := FStore.GetXmlSent(Doc.Id);

  ResetIssueResult(Result);
  try
    Result := FNFe.Cancel(Xml, Doc.Chave, Trim(AJustificativa));
    { Gateways report the event outcome only; keep the document identity. }
    if Result.Chave = '' then
      Result.Chave := Doc.Chave;
    if Result.Numero = '' then
      Result.Numero := Doc.Numero;
    if Result.Serie = '' then
      Result.Serie := Doc.Serie;
    if Result.Cnpj = '' then
      Result.Cnpj := Doc.Cnpj;
    if Result.Ambiente = '' then
      Result.Ambiente := Doc.Ambiente;
    if Result.CodigoVerificacao = '' then
      Result.CodigoVerificacao := Doc.CodigoVerificacao;
    if Result.Link = '' then
      Result.Link := Doc.Link;
    if Result.Success then
    begin
      { Keep the authorized document in xml_result; the cancellation event is
        appended to the event trail. }
      FStore.FinishDocument(Doc.Id, dsCancelled, Result.CStat, Result.XMotivo,
        Result.Protocolo, Doc.CodigoVerificacao, Doc.Link, Xml,
        BackendToStr(FConfig.Backend));
      FStore.AddEvent(Doc.Id, 'cancel', Result.CStat, Result.XMotivo,
        Result.Protocolo, Result.XmlResult, ARequestId);
    end
    else
      FStore.AddEvent(Doc.Id, 'cancel_rejected', Result.CStat, Result.XMotivo,
        Result.Protocolo, Result.XmlResult, ARequestId);
  except
    on E: Exception do
    begin
      FStore.AddEvent(Doc.Id, 'cancel_error', 0, E.Message, '', '', ARequestId);
      raise;
    end;
  end;
end;

function TDFeServices.StatusNFe: TServiceStatus;
begin
  Result := FNFe.ServiceStatus;
end;

function TDFeServices.SignNFe(const AXml: string): string;
begin
  if Trim(AXml) = '' then
    raise BadRequest('The NFe XML body is required');
  Result := FNFe.Sign(AXml);
end;

{ --------------------------------------------------------------------- NFSe }

function TDFeServices.IssueNFSe(const AJson, AIdempotencyKey: string;
  const ARequestId: string; const ASincrono: Boolean): TIssueResult;
begin
  FOperationLock.Enter;
  try
    Result := DoIssueNFSe(AJson, AIdempotencyKey, ARequestId, ASincrono);
  finally
    FOperationLock.Leave;
  end;
end;

function TDFeServices.DoIssueNFSe(const AJson, AIdempotencyKey: string;
  const ARequestId: string; const ASincrono: Boolean): TIssueResult;
var
  Rps: TRpsRequest;
  Doc, Existing: TDocument;
  Payload: string;
begin
  Rps := ParseRps(AJson);
  ValidateRps(Rps);
  Payload := HashPayload(CanonicalRps(Rps));

  ResetDocument(Doc);
  Doc.Kind := dkNFSe;
  Doc.Chave := Rps.Number;
  Doc.Numero := Rps.Number;
  Doc.Serie := Rps.Series;
  Doc.Cnpj := Rps.Provider.Cnpj;
  Doc.Status := dsProcessing;
  Doc.Ambiente := FConfig.NFSeAmbiente;
  Doc.Backend := BackendToStr(FConfig.Backend);
  Doc.RequestId := ARequestId;
  Doc.Id := 0;

  if AIdempotencyKey <> '' then
  begin
    Existing := FStore.FindByIdempotency(dkNFSe, AIdempotencyKey);
    if Existing.Id > 0 then
    begin
      if (Existing.PayloadHash <> '') and (Existing.PayloadHash <> Payload) then
        raise Conflict('idempotency_conflict',
          'This Idempotency-Key was already used with a different payload',
          DetailField('idempotencyKey', AIdempotencyKey));
      { A processing row can only belong to a previous process: operations are
        serialized in this one. Retry it together with failed documents. }
      if Existing.Status in [dsProcessing, dsError] then
        Doc.Id := Existing.Id
      else
        begin Result := ReplayDocument(Existing); Exit; end;
    end;
  end;

  if Doc.Id = 0 then
  begin
    Existing := FStore.FindByChave(dkNFSe, Rps.Number);
    if Existing.Id > 0 then
    begin
      { A processing row can only belong to a previous process: operations are
        serialized in this one. Retry it together with failed documents. }
      if Existing.Status in [dsProcessing, dsError] then
        Doc.Id := Existing.Id
      else
        begin Result := ReplayDocument(Existing); Exit; end;
    end;
  end;

  if Doc.Id > 0 then
    FStore.ResetForRetry(Doc.Id, AJson, Payload, AIdempotencyKey, ARequestId)
  else
    Doc.Id := FStore.InsertDocument(Doc, AJson, Payload, AIdempotencyKey);

  try
    Result := FNFSe.Issue(Rps, ASincrono);
    if Result.Numero = '' then
      Result.Numero := Rps.Number;
    if Result.Chave = '' then
      Result.Chave := Rps.Number;
    FStore.FinishDocument(Doc.Id, Result.Status, Result.CStat, Result.XMotivo,
      Result.Protocolo, Result.CodigoVerificacao, Result.Link, Result.XmlResult,
      BackendToStr(FConfig.Backend));
    FStore.AddEvent(Doc.Id, 'issue', Result.CStat, Result.XMotivo,
      Result.Protocolo, Result.XmlResult, ARequestId);
  except
    on E: Exception do
    begin
      FStore.MarkError(Doc.Id, E.Message);
      FStore.AddEvent(Doc.Id, 'issue_error', 0, E.Message, '', '', ARequestId);
      raise;
    end;
  end;
end;

function TDFeServices.CancelNFSe(const ANumero, ACodigo, AMotivo,
  ARequestId: string): TIssueResult;
begin
  FOperationLock.Enter;
  try
    Result := DoCancelNFSe(ANumero, ACodigo, AMotivo, ARequestId);
  finally
    FOperationLock.Leave;
  end;
end;

function TDFeServices.DoCancelNFSe(const ANumero, ACodigo, AMotivo,
  ARequestId: string): TIssueResult;
var
  Doc: TDocument;
  Codigo, Xml: string;
begin
  if Trim(AMotivo) = '' then
    raise BadRequest('The cancellation reason is required',
      DetailField('motivo', 'required'));

  Doc := FStore.FindByChave(dkNFSe, OnlyDigits(ANumero));
  if Doc.Id = 0 then
    raise NotFound('NFS-e ' + ANumero);

  if Doc.Status = dsCancelled then
    begin Result := ReplayDocument(Doc); Exit; end;
  if Doc.Status <> dsAuthorized then
    raise Conflict('not_cancellable',
      'Only authorized NFS-e documents can be cancelled',
      DetailField('status', DocStatusToStr(Doc.Status)));

  Codigo := ACodigo;
  if Codigo = '' then
    Codigo := Doc.CodigoVerificacao;

  Xml := FStore.GetXmlResult(Doc.Id);
  if Xml = '' then
    Xml := FStore.GetXmlSent(Doc.Id);

  try
    Result := FNFSe.Cancel(Doc.Numero, Codigo, Trim(AMotivo));
    if Result.Chave = '' then
      Result.Chave := Doc.Chave;
    if Result.Numero = '' then
      Result.Numero := Doc.Numero;
    if Result.Serie = '' then
      Result.Serie := Doc.Serie;
    if Result.Cnpj = '' then
      Result.Cnpj := Doc.Cnpj;
    if Result.Ambiente = '' then
      Result.Ambiente := Doc.Ambiente;
    if Result.CodigoVerificacao = '' then
      Result.CodigoVerificacao := Doc.CodigoVerificacao;
    if Result.Link = '' then
      Result.Link := Doc.Link;
    if Result.Success then
    begin
      FStore.FinishDocument(Doc.Id, dsCancelled, Result.CStat, Result.XMotivo,
        Result.Protocolo, Doc.CodigoVerificacao, Doc.Link, Xml,
        BackendToStr(FConfig.Backend));
      FStore.AddEvent(Doc.Id, 'cancel', Result.CStat, Result.XMotivo,
        Result.Protocolo, Result.XmlResult, ARequestId);
    end
    else
      FStore.AddEvent(Doc.Id, 'cancel_rejected', Result.CStat, Result.XMotivo,
        Result.Protocolo, Result.XmlResult, ARequestId);
  except
    on E: Exception do
    begin
      FStore.AddEvent(Doc.Id, 'cancel_error', 0, E.Message, '', '', ARequestId);
      raise;
    end;
  end;
end;

{ ---------------------------------------------------------------- read model }

function TDFeServices.GetDocument(const AKind: TDFeKind;
  const AChave: string): TDocument;
begin
  Result := FStore.FindByChave(AKind, AChave);
  if Result.Id = 0 then
    raise NotFound(UpperCase(DFeKindToStr(AKind)) + ' ' + AChave);
end;

function TDFeServices.FindDocument(const AKind: TDFeKind;
  const AChave: string): TDocument;
begin
  Result := FStore.FindByChave(AKind, AChave);
end;

function TDFeServices.ListDocuments(const AKind, AStatus: string;
  const ALimit, AOffset: Integer): TDocumentArray;
var
  Lim, Off: Integer;
begin
  Lim := ALimit;
  if Lim <= 0 then
    Lim := 50;
  if Lim > 200 then
    Lim := 200;
  Off := AOffset;
  if Off < 0 then
    Off := 0;
  Result := FStore.ListDocuments(LowerCase(AKind), LowerCase(AStatus), Lim, Off);
end;

function TDFeServices.GetXml(const AKind: TDFeKind; const AChave,
  AWhich: string): string;
var
  Doc: TDocument;
  Sent, Authorized: string;
begin
  Doc := FStore.FindByChave(AKind, AChave);
  if Doc.Id = 0 then
    raise NotFound(UpperCase(DFeKindToStr(AKind)) + ' ' + AChave);

  Sent := FStore.GetXmlSent(Doc.Id);
  Authorized := FStore.GetXmlResult(Doc.Id);

  if SameText(AWhich, 'sent') then
    Result := Sent
  else if SameText(AWhich, 'authorized') then
    Result := Authorized
  else if Authorized <> '' then
    Result := Authorized
  else
    Result := Sent;

  if Result = '' then
    raise NotFound('XML for ' + UpperCase(DFeKindToStr(AKind)) + ' ' + AChave);
end;

function TDFeServices.GetEvents(const AKind: TDFeKind;
  const AChave: string): string;
var
  Doc: TDocument;
begin
  Doc := FStore.FindByChave(AKind, AChave);
  if Doc.Id = 0 then
    raise NotFound(UpperCase(DFeKindToStr(AKind)) + ' ' + AChave);
  Result := FStore.EventsAsJson(Doc.Id);
end;

function TDFeServices.Stats: string;
begin
  Result := FStore.StatsAsJson;
end;

function TDFeServices.Ping: Boolean;
begin
  Result := FStore.Ping;
end;

end.
