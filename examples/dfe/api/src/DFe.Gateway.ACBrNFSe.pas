unit DFe.Gateway.ACBrNFSe;
{ Production NFS-e backend built on ACBrNFSe (ABRASF providers).

  Compiled only with -dUSE_ACBR and the ACBr Lazarus packages installed. The
  NFS-e provider is chosen by ACBr from the city code plus the <Provedor>.ini
  files configured in DFE_NFSE_INI_PROVEDOR.

  ACBr components are not thread safe: every call is serialized through FLock. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, SyncObjs,
  ACBrNFSe, ACBrNFSeNotasFiscais, ACBrNFSeConfiguracoes,
  ACBrDFeConfiguracoes, ACBrDFeSSL,
  pcnConversao, pnfsConversao, pnfsNFSe,
  DFe.Types, DFe.Config, DFe.Log, DFe.Gateway;

type
  TACBrNFSeGateway = class(TInterfacedObject, INFSeGateway)
  private
    FConfig: TDFeConfig;
    FNFSe: TACBrNFSe;
    FLock: TCriticalSection;
    procedure Configure;
    procedure FillRps(ANFSe: TNFSe; const ARps: TRpsRequest);
    procedure FillResult(const ANota: NotaFiscal; const ARps: TRpsRequest;
      const AOk: Boolean; var AResult: TIssueResult);
  public
    constructor Create(const AConfig: TDFeConfig);
    destructor Destroy; override;
    function Issue(const ARps: TRpsRequest; const ASincrono: Boolean): TIssueResult;
    function Cancel(const ANumero, ACodigo, AMotivo: string): TIssueResult;
  end;

implementation

constructor TACBrNFSeGateway.Create(const AConfig: TDFeConfig);
begin
  inherited Create;
  FConfig := AConfig;
  FLock := TCriticalSection.Create;
  FNFSe := TACBrNFSe.Create(nil);
  try
    Configure;
  except
    FNFSe.Free;
    FLock.Free;
    raise;
  end;
end;

destructor TACBrNFSeGateway.Destroy;
begin
  if FNFSe <> nil then
    FNFSe.Free;
  FLock.Free;
  inherited Destroy;
end;

procedure TACBrNFSeGateway.Configure;
var
  CityCode: Integer;
begin
  FNFSe.Configuracoes.Geral.PathIniCidades := FConfig.NFSeIniCidades;
  FNFSe.Configuracoes.Geral.PathIniProvedor := FConfig.NFSeIniProvedor;

  CityCode := StrToIntDef(FConfig.NFSeCityCode, 0);
  if CityCode > 0 then
    FNFSe.Configuracoes.Geral.CodigoMunicipio := CityCode;

  FNFSe.Configuracoes.Geral.SSLLib := libOpenSSL;
  FNFSe.Configuracoes.Geral.SSLCryptLib := cryOpenSSL;
  FNFSe.Configuracoes.Geral.SSLHttpLib := httpOpenSSL;
  FNFSe.Configuracoes.Geral.SSLXmlSignLib := xsLibXml2;

  FNFSe.Configuracoes.Geral.Emitente.CNPJ := FConfig.EmitterCnpj;
  FNFSe.Configuracoes.Geral.Emitente.InscMun := FConfig.EmitterIm;
  FNFSe.Configuracoes.Geral.Emitente.RazSocial := FConfig.EmitterName;

  FNFSe.Configuracoes.WebServices.UF := FConfig.NFSeUF;
  if FConfig.NFSeAmbienteProducao then
    FNFSe.Configuracoes.WebServices.Ambiente := taProducao
  else
    FNFSe.Configuracoes.WebServices.Ambiente := taHomologacao;
  FNFSe.Configuracoes.WebServices.TimeOut := FConfig.TimeoutMs;
  FNFSe.Configuracoes.WebServices.Tentativas := FConfig.Retries;
  FNFSe.Configuracoes.WebServices.SSLType := LT_TLSv1_2;

  FNFSe.Configuracoes.Certificados.ArquivoPFX := FConfig.CertPfx;
  FNFSe.Configuracoes.Certificados.Senha := FConfig.CertPassword;
  if FConfig.CertSerial <> '' then
    FNFSe.Configuracoes.Certificados.NumeroSerie := FConfig.CertSerial;

  if FConfig.SchemasPath <> '' then
    FNFSe.Configuracoes.Arquivos.PathSchemas := FConfig.SchemasPath;
end;

procedure TACBrNFSeGateway.FillRps(ANFSe: TNFSe; const ARps: TRpsRequest);
var
  Ok: Boolean;
  Lote: Integer;
begin
  ANFSe.IdentificacaoRps.Numero := ARps.Number;
  ANFSe.IdentificacaoRps.Serie := ARps.Series;
  ANFSe.IdentificacaoRps.Tipo := StrToTipoRPS(Ok, ARps.RpsType);
  if not Ok then
    ANFSe.IdentificacaoRps.Tipo := trRPS;

  if ARps.EmissionDate <> '' then
  begin
    if not ParseDateIso(ARps.EmissionDate, ANFSe.DataEmissao) then
      ANFSe.DataEmissao := Now;
  end
  else
    ANFSe.DataEmissao := Now;

  ANFSe.Competencia := ARps.Competence;
  ANFSe.NaturezaOperacao := StrToNaturezaOperacao(Ok, ARps.NatureOfOperation);
  if not Ok then
    ANFSe.NaturezaOperacao := no1;
  ANFSe.RegimeEspecialTributacao :=
    StrToRegimeEspecialTributacao(Ok, ARps.SpecialTaxRegime);
  if not Ok then
    ANFSe.RegimeEspecialTributacao := retNenhum;
  if ARps.SimplesNacional then
    ANFSe.OptanteSimplesNacional := snSim
  else
    ANFSe.OptanteSimplesNacional := snNao;
  if ARps.CulturalIncentive then
    ANFSe.IncentivadorCultural := snSim
  else
    ANFSe.IncentivadorCultural := snNao;
  if ARps.Production then
    ANFSe.Producao := snSim
  else
    ANFSe.Producao := snNao;

  { prestador }
  ANFSe.Prestador.Cnpj := ARps.Provider.Cnpj;
  ANFSe.Prestador.InscricaoMunicipal := ARps.Provider.Im;
  ANFSe.Prestador.RazaoSocial := ARps.Provider.Name;
  ANFSe.Prestador.Email := ARps.Provider.Email;
  ANFSe.Prestador.Telefone := ARps.Provider.Phone;

  { tomador }
  if ARps.Taker.Cnpj <> '' then
    ANFSe.Tomador.IdentificacaoTomador.CpfCnpj := ARps.Taker.Cnpj
  else
    ANFSe.Tomador.IdentificacaoTomador.CpfCnpj := ARps.Taker.Cpf;
  ANFSe.Tomador.IdentificacaoTomador.InscricaoMunicipal := ARps.Taker.Im;
  ANFSe.Tomador.RazaoSocial := ARps.Taker.Name;
  ANFSe.Tomador.Contato.Email := ARps.Taker.Email;
  ANFSe.Tomador.Contato.Telefone := ARps.Taker.Phone;
  if ARps.Taker.Address.Street <> '' then
  begin
    ANFSe.Tomador.Endereco.EnderecoInformado := True;
    ANFSe.Tomador.Endereco.Endereco := ARps.Taker.Address.Street;
    ANFSe.Tomador.Endereco.Numero := ARps.Taker.Address.Number;
    ANFSe.Tomador.Endereco.Complemento := ARps.Taker.Address.Complement;
    ANFSe.Tomador.Endereco.Bairro := ARps.Taker.Address.District;
    ANFSe.Tomador.Endereco.CodigoMunicipio := ARps.Taker.Address.CityCode;
    ANFSe.Tomador.Endereco.UF := ARps.Taker.Address.State;
    ANFSe.Tomador.Endereco.CEP := OnlyDigits(ARps.Taker.Address.ZipCode);
  end;

  { servico }
  ANFSe.Servico.ItemListaServico := ARps.Service.ItemListService;
  ANFSe.Servico.CodigoCnae := ARps.Service.Cnae;
  ANFSe.Servico.CodigoTributacaoMunicipio := ARps.Service.MunicipalTaxCode;
  ANFSe.Servico.Discriminacao := ARps.Service.Description;
  ANFSe.Servico.CodigoMunicipio := ARps.Service.CityCode;
  if ARps.Service.CityCode = '' then
    ANFSe.Servico.CodigoMunicipio := FConfig.NFSeCityCode;
  ANFSe.Servico.MunicipioIncidencia := StrToIntDef(
    OnlyDigits(ARps.Service.IncidenceCityCode),
    StrToIntDef(FConfig.NFSeCityCode, 0));
  ANFSe.Servico.ExigibilidadeISS :=
    StrToExigibilidadeISS(Ok, ARps.Service.IssExigibility);
  if not Ok then
    ANFSe.Servico.ExigibilidadeISS := exiExigivel;

  { valores }
  ANFSe.Servico.Valores.ValorServicos := ARps.Service.Values.Service;
  ANFSe.Servico.Valores.ValorDeducoes := ARps.Service.Values.Deductions;
  ANFSe.Servico.Valores.ValorPis := ARps.Service.Values.Pis;
  ANFSe.Servico.Valores.ValorCofins := ARps.Service.Values.Cofins;
  ANFSe.Servico.Valores.ValorInss := ARps.Service.Values.Inss;
  ANFSe.Servico.Valores.ValorIr := ARps.Service.Values.Ir;
  ANFSe.Servico.Valores.ValorCsll := ARps.Service.Values.Csll;
  ANFSe.Servico.Valores.OutrasRetencoes := ARps.Service.Values.OtherWithholdings;
  ANFSe.Servico.Valores.DescontoCondicionado :=
    ARps.Service.Values.ConditionalDiscount;
  ANFSe.Servico.Valores.DescontoIncondicionado :=
    ARps.Service.Values.UnconditionalDiscount;
  ANFSe.Servico.Valores.Aliquota := ARps.Service.Values.IssRate;
  if ARps.Service.Values.IssWithheld then
    ANFSe.Servico.Valores.IssRetido := stRetencao
  else
    ANFSe.Servico.Valores.IssRetido := stNormal;
  ANFSe.Servico.Valores.ValorIss :=
    RoundMoney(ARps.Service.Values.Service * ARps.Service.Values.IssRate / 100);
  ANFSe.Servico.Valores.BaseCalculo :=
    RoundMoney(ARps.Service.Values.Service - ARps.Service.Values.Deductions);

  Lote := StrToIntDef(OnlyDigits(ARps.Lote),
    StrToIntDef(OnlyDigits(FConfig.NFSeLote), 1));
  if Lote < 1 then
    Lote := 1;
  ANFSe.NumeroLote := IntToStr(Lote);
  ANFSe.OutrasInformacoes := ARps.AdditionalInfo;
end;

procedure TACBrNFSeGateway.FillResult(const ANota: NotaFiscal;
  const ARps: TRpsRequest; const AOk: Boolean; var AResult: TIssueResult);
begin
  if ANota = nil then
  begin
    AResult.Numero := ARps.Number;
    AResult.Serie := ARps.Series;
    AResult.Chave := ARps.Number;
    AResult.Success := False;
    AResult.Status := dsRejected;
    AResult.XMotivo := 'NFS-e was not returned by the municipality';
    Exit;
  end;

  AResult.Numero := ANota.NFSe.Numero;
  if AResult.Numero = '' then
    AResult.Numero := ARps.Number;
  AResult.Serie := ARps.Series;
  AResult.Chave := ANota.NFSe.ChaveNFSe;
  if AResult.Chave = '' then
    AResult.Chave := AResult.Numero;
  AResult.CodigoVerificacao := ANota.NFSe.CodigoVerificacao;
  AResult.Link := ANota.NFSe.Link;
  AResult.Protocolo := ANota.NFSe.Protocolo;
  AResult.Cnpj := ARps.Provider.Cnpj;
  AResult.XmlResult := ANota.XMLNFSe;
  AResult.Success := AOk or ANota.Confirmada;
  if AResult.Success then
  begin
    AResult.Status := dsAuthorized;
    AResult.CStat := 100;
    AResult.XMotivo := 'NFS-e emitida com sucesso';
  end
  else
  begin
    AResult.Status := dsRejected;
    AResult.CStat := 0;
    AResult.XMotivo := ANota.Msg;
    if AResult.XMotivo = '' then
      AResult.XMotivo := 'NFS-e rejected by the municipality';
  end;
end;

function TACBrNFSeGateway.Issue(const ARps: TRpsRequest;
  const ASincrono: Boolean): TIssueResult;
var
  Lote: string;
  Ok: Boolean;
begin
  ResetIssueResult(Result);
  Result.Numero := ARps.Number;
  Result.Serie := ARps.Series;
  Result.Chave := ARps.Number;
  Result.Cnpj := ARps.Provider.Cnpj;
  Result.Ambiente := FConfig.NFSeAmbiente;

  FLock.Enter;
  try
    try
      FNFSe.NotasFiscais.Clear;
      FillRps(FNFSe.NotasFiscais.Add.NFSe, ARps);

      Lote := ARps.Lote;
      if Lote = '' then
        Lote := FConfig.NFSeLote;
      FNFSe.NotasFiscais.NumeroLote := Lote;
      FNFSe.NotasFiscais.Transacao := True;

      if ASincrono then
        Ok := FNFSe.EnviarSincrono(Lote)
      else
        Ok := FNFSe.Enviar(Lote);

      Result.XmlSent := FNFSe.NotasFiscais.XMLLoteAssinado;
      if Result.XmlSent = '' then
        Result.XmlSent := FNFSe.NotasFiscais.XMLLoteOriginal;

      if FNFSe.NotasFiscais.Count > 0 then
        FillResult(FNFSe.NotasFiscais.Items[0], ARps, Ok, Result)
      else
        FillResult(nil, ARps, Ok, Result);
    except
      on E: EDFeError do
        raise;
      on E: Exception do
      begin
        LogException('acbr nfse issue failed', E);
        raise UpstreamError('NFS-e transmission failed',
          DetailField('error', E.Message));
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

function TACBrNFSeGateway.Cancel(const ANumero, ACodigo,
  AMotivo: string): TIssueResult;
var
  Ok: Boolean;
begin
  ResetIssueResult(Result);
  Result.Numero := ANumero;
  Result.Chave := ANumero;
  Result.CodigoVerificacao := ACodigo;
  Result.Ambiente := FConfig.NFSeAmbiente;

  FLock.Enter;
  try
    try
      Ok := FNFSe.CancelarNFSe(ACodigo, ANumero, AMotivo);
      Result.Success := Ok;
      if Ok then
      begin
        Result.Status := dsCancelled;
        Result.CStat := 135;
        Result.XMotivo := 'NFS-e cancelada com sucesso';
      end
      else
      begin
        Result.Status := dsRejected;
        Result.CStat := 0;
        Result.XMotivo := 'NFS-e cancellation was not accepted';
      end;

      if FNFSe.NotasFiscais.Count > 0 then
      begin
        if FNFSe.NotasFiscais.Items[0].Msg <> '' then
          Result.XMotivo := FNFSe.NotasFiscais.Items[0].Msg;
        Result.XmlResult := FNFSe.NotasFiscais.Items[0].XMLNFSe;
        if Result.XmlResult = '' then
          Result.XmlResult := FNFSe.NotasFiscais.Items[0].NFSe.XML;
      end;
    except
      on E: EDFeError do
        raise;
      on E: Exception do
      begin
        LogException('acbr nfse cancel failed', E);
        raise UpstreamError('NFS-e cancellation failed',
          DetailField('error', E.Message));
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

end.
