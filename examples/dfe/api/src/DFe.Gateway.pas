unit DFe.Gateway;
{ Fiscal backend abstraction. The production backend is ACBr (DFe.Gateway.ACBr);
  the mock backend makes local development and CI possible without a certificate. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, StrUtils, Classes, DFe.Types, DFe.Config, DFe.Log;

type
  INFeGateway = interface
    ['{6E1B2C3A-0D1E-4B5A-9C7F-1A2B3C4D5E6F}']
    function Issue(const AXml: string; const ASincrono: Boolean): TIssueResult;
    function Cancel(const AXml, AChave, AJustificativa: string): TIssueResult;
    function ServiceStatus: TServiceStatus;
    function Sign(const AXml: string): string;
  end;

  INFSeGateway = interface
    ['{7F2C3D4B-1E2F-4C6B-8D9A-2B3C4D5E6F70}']
    function Issue(const ARps: TRpsRequest; const ASincrono: Boolean): TIssueResult;
    function Cancel(const ANumero, ACodigo, AMotivo: string): TIssueResult;
  end;

  TMockNFeGateway = class(TInterfacedObject, INFeGateway)
  private
    FConfig: TDFeConfig;
  public
    constructor Create(const AConfig: TDFeConfig);
    function Issue(const AXml: string; const ASincrono: Boolean): TIssueResult;
    function Cancel(const AXml, AChave, AJustificativa: string): TIssueResult;
    function ServiceStatus: TServiceStatus;
    function Sign(const AXml: string): string;
  end;

  TMockNFSeGateway = class(TInterfacedObject, INFSeGateway)
  private
    FConfig: TDFeConfig;
    function BuildRpsXml(const ARps: TRpsRequest): string;
  public
    constructor Create(const AConfig: TDFeConfig);
    function Issue(const ARps: TRpsRequest; const ASincrono: Boolean): TIssueResult;
    function Cancel(const ANumero, ACodigo, AMotivo: string): TIssueResult;
  end;

implementation

{ --------------------------------------------------------------------- NFe }

constructor TMockNFeGateway.Create(const AConfig: TDFeConfig);
begin
  inherited Create;
  FConfig := AConfig;
end;

function TMockNFeGateway.Issue(const AXml: string;
  const ASincrono: Boolean): TIssueResult;
var
  Key, Prot, Number, Series, IsoNow: string;
  ProtXml: string;
begin
  ResetIssueResult(Result);
  Result.XmlSent := AXml;
  Result.Ambiente := FConfig.NFeAmbiente;

  Key := ExtractNFeKey(AXml);
  if Key = '' then
    raise Unprocessable('missing_nfe_key',
      'The NFe XML must contain infNFe with Id="NFe<44 digits>"');
  if not IsValidNFeKey(Key) then
    raise Unprocessable('invalid_nfe_key',
      'The NFe access key has an invalid check digit or format', DetailField('chave', Key));

  Number := Copy(Key, 26, 9);
  Series := Copy(Key, 23, 3);
  Result.Chave := Key;
  Result.Numero := Number;
  Result.Serie := Series;
  Result.Cnpj := ExtractNFeEmitCnpj(AXml);
  if Result.Cnpj = '' then
    Result.Cnpj := FConfig.EmitterCnpj;

  Sleep(80);

  { Simulates a transient transport failure, for exercising error/retry paths. }
  if Pos('MOCK-ERROR', UpperCase(AXml)) > 0 then
    raise UpstreamError('Simulated NF-e gateway failure (mock)');

  if Pos('MOCK-REJECT', UpperCase(AXml)) > 0 then
  begin
    Result.Success := False;
    Result.Status := dsRejected;
    Result.CStat := 539;
    Result.XMotivo := 'Rejeicao: Duplicidade de NF-e com diferenca na Chave de Acesso (mock)';
    Result.XmlResult := AXml;
    Exit;
  end;

  IsoNow := NowIso;
  Prot := '1' + FormatDateTime('yyyymmddhhnnss', Now);
  ProtXml :=
    '<protNFe versao="4.00"><infProt>' +
    '<tpAmb>' + IfThen(FConfig.NFeAmbienteProducao, '1', '2') + '</tpAmb>' +
    '<verAplic>MOCK-' + DFE_API_VERSION + '</verAplic>' +
    '<chNFe>' + Key + '</chNFe>' +
    '<dhRecbto>' + IsoNow + '</dhRecbto>' +
    '<nProt>' + Prot + '</nProt>' +
    '<cStat>100</cStat>' +
    '<xMotivo>Autorizado o uso da NF-e (mock)</xMotivo>' +
    '</infProt></protNFe>';

  Result.Success := True;
  Result.Status := dsAuthorized;
  Result.CStat := 100;
  Result.XMotivo := 'Autorizado o uso da NF-e (mock)';
  Result.Protocolo := Prot;
  Result.XmlResult := BuildNfeProc(AXml, ProtXml);
end;

function TMockNFeGateway.Cancel(const AXml, AChave,
  AJustificativa: string): TIssueResult;
begin
  ResetIssueResult(Result);
  Result.Chave := AChave;
  Result.Ambiente := FConfig.NFeAmbiente;

  if Length(Trim(AJustificativa)) < 15 then
    raise Unprocessable('invalid_justification',
      'The cancellation justification must have at least 15 characters');

  Sleep(50);
  Result.Success := True;
  Result.Status := dsCancelled;
  Result.CStat := 135;
  Result.XMotivo := 'Evento registrado e vinculado a NF-e (mock)';
  Result.Protocolo := '1' + FormatDateTime('yyyymmddhhnnss', Now);
  Result.XmlResult :=
    '<procEventoNFe versao="1.00"><evento><infEvento>' +
    '<chNFe>' + AChave + '</chNFe><tpEvento>110111</tpEvento>' +
    '<xJust>' + XmlEscape(Trim(AJustificativa)) + '</xJust>' +
    '</infEvento></evento><retEvento><infEvento>' +
    '<chNFe>' + AChave + '</chNFe><cStat>135</cStat>' +
    '<xMotivo>Evento registrado e vinculado a NF-e (mock)</xMotivo>' +
    '</infEvento></retEvento></procEventoNFe>';
end;

function TMockNFeGateway.ServiceStatus: TServiceStatus;
begin
  ResetServiceStatus(Result);
  Result.Online := True;
  Result.UF := FConfig.NFeUF;
  Result.Ambiente := FConfig.NFeAmbiente;
  Result.Versao := FConfig.NFeVersion;
  Result.CStat := 107;
  Result.XMotivo := 'Servico em Operacao (mock)';
  Result.Tempo := 42;
end;

function TMockNFeGateway.Sign(const AXml: string): string;
begin
  Result := '';
  raise EDFeError.Create(501, 'not_implemented',
    'XML signing is only available with the ACBr backend');
end;

{ -------------------------------------------------------------------- NFSe }

constructor TMockNFSeGateway.Create(const AConfig: TDFeConfig);
begin
  inherited Create;
  FConfig := AConfig;
end;

function TMockNFSeGateway.BuildRpsXml(const ARps: TRpsRequest): string;
begin
  Result :=
    '<?xml version="1.0" encoding="UTF-8"?>' +
    '<Rps xmlns="' + NFSE_NAMESPACE + '">' +
    '<InfRps Id="rps' + XmlEscape(ARps.Number) + '">' +
    '<IdentificacaoRps><Numero>' + XmlEscape(ARps.Number) + '</Numero>' +
    '<Serie>' + XmlEscape(ARps.Series) + '</Serie><Tipo>1</Tipo></IdentificacaoRps>' +
    '<DataEmissao>' + XmlEscape(ARps.EmissionDate) + '</DataEmissao>' +
    '<NaturezaOperacao>' + XmlEscape(ARps.NatureOfOperation) + '</NaturezaOperacao>' +
    '<Prestador><Cnpj>' + XmlEscape(ARps.Provider.Cnpj) + '</Cnpj>' +
    '<InscricaoMunicipal>' + XmlEscape(ARps.Provider.Im) + '</InscricaoMunicipal></Prestador>' +
    '<Tomador><IdentificacaoTomador><CpfCnpj><Cnpj>' +
    XmlEscape(ARps.Taker.Cnpj) + '</Cnpj></CpfCnpj></IdentificacaoTomador>' +
    '<RazaoSocial>' + XmlEscape(ARps.Taker.Name) + '</RazaoSocial></Tomador>' +
    '<Servico><ItemListaServico>' + XmlEscape(ARps.Service.ItemListService) +
    '</ItemListaServico><Discriminacao>' + XmlEscape(ARps.Service.Description) +
    '</Discriminacao><CodigoMunicipio>' + XmlEscape(ARps.Service.CityCode) +
    '</CodigoMunicipio><Valores><ValorServicos>' +
    FormatFloat('0.00', ARps.Service.Values.Service) +
    '</ValorServicos><ValorIss>' + FormatFloat('0.00', ARps.Service.Values.Service *
      ARps.Service.Values.IssRate / 100) +
    '</ValorIss></Valores></Servico>' +
    '</InfRps></Rps>';
end;

function TMockNFSeGateway.Issue(const ARps: TRpsRequest;
  const ASincrono: Boolean): TIssueResult;
var
  Code: string;
begin
  ResetIssueResult(Result);
  Result.Numero := ARps.Number;
  Result.Serie := ARps.Series;
  Result.Chave := ARps.Number;
  Result.Cnpj := ARps.Provider.Cnpj;
  Result.Ambiente := FConfig.NFSeAmbiente;
  Result.XmlSent := BuildRpsXml(ARps);

  Sleep(80);

  Code := UpperCase(Copy(StringReplace(NewUuid, '-', '', [rfReplaceAll]), 1, 8));
  Result.CodigoVerificacao := Code;
  Result.Protocolo := '1' + FormatDateTime('yyyymmddhhnnss', Now);
  Result.Link := 'https://mock.local/nfse/' + ARps.Number + '?codigo=' + Code;
  Result.Success := True;
  Result.Status := dsAuthorized;
  Result.CStat := 100;
  Result.XMotivo := 'NFS-e emitida com sucesso (mock)';
  Result.XmlResult :=
    '<?xml version="1.0" encoding="UTF-8"?>' +
    '<NFSe xmlns="' + NFSE_NAMESPACE + '">' +
    '<Numero>' + XmlEscape(ARps.Number) + '</Numero>' +
    '<CodigoVerificacao>' + Code + '</CodigoVerificacao>' +
    '<Prestador><Cnpj>' + XmlEscape(ARps.Provider.Cnpj) + '</Cnpj></Prestador>' +
    '<Tomador><RazaoSocial>' + XmlEscape(ARps.Taker.Name) + '</RazaoSocial></Tomador>' +
    '<Servico><Discriminacao>' + XmlEscape(ARps.Service.Description) +
    '</Discriminacao><ValorServicos>' +
    FormatFloat('0.00', ARps.Service.Values.Service) +
    '</ValorServicos></Servico>' +
    '</NFSe>';
end;

function TMockNFSeGateway.Cancel(const ANumero, ACodigo,
  AMotivo: string): TIssueResult;
begin
  ResetIssueResult(Result);
  Result.Chave := ANumero;
  Result.Numero := ANumero;
  Result.Ambiente := FConfig.NFSeAmbiente;
  Sleep(50);
  Result.Success := True;
  Result.Status := dsCancelled;
  Result.CStat := 135;
  Result.XMotivo := 'NFS-e cancelada (mock)';
  Result.Protocolo := '1' + FormatDateTime('yyyymmddhhnnss', Now);
  Result.CodigoVerificacao := ACodigo;
  Result.XmlResult :=
    '<NFSeCancelamento xmlns="' + NFSE_NAMESPACE + '">' +
    '<Numero>' + XmlEscape(ANumero) + '</Numero>' +
    '<Motivo>' + XmlEscape(AMotivo) + '</Motivo>' +
    '<cStat>135</cStat></NFSeCancelamento>';
end;

end.
