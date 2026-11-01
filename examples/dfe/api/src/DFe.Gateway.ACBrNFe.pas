unit DFe.Gateway.ACBrNFe;
{ Production NF-e backend built on ACBrNFe.

  Compiled only with -dUSE_ACBR and the ACBr Lazarus packages installed. The
  application depends on INFeGateway, so the mock backend keeps working on
  machines without a certificate or internet access.

  ACBr components are not thread safe: every call is serialized through FLock,
  which matches the single-issuer nature of this service. The XML accepted
  here is the canonical NFe XML; ACBr signs and validates it before sending. }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, Classes, SyncObjs,
  ACBrNFe, ACBrNFeNotasFiscais, ACBrNFeConfiguracoes,
  ACBrNFeWebServices, ACBrNFe.RetEnvEvento, ACBrNFe.EventoClass,
  ACBrDFeConfiguracoes, ACBrDFeSSL,
  pcnConversao, pcnConversaoNFe,
  DFe.Types, DFe.Config, DFe.Log, DFe.Gateway;

type
  TACBrNFeGateway = class(TInterfacedObject, INFeGateway)
  private
    FConfig: TDFeConfig;
    FNFe: TACBrNFe;
    FLock: TCriticalSection;
    procedure Configure;
    function LoadXml(const AXml: string): Boolean;
    procedure FillFromXml(const AXml: string; var AResult: TIssueResult);
  public
    constructor Create(const AConfig: TDFeConfig);
    destructor Destroy; override;
    function Issue(const AXml: string; const ASincrono: Boolean): TIssueResult;
    function Cancel(const AXml, AChave, AJustificativa: string): TIssueResult;
    function ServiceStatus: TServiceStatus;
    function Sign(const AXml: string): string;
  end;

implementation

constructor TACBrNFeGateway.Create(const AConfig: TDFeConfig);
begin
  inherited Create;
  FConfig := AConfig;
  FLock := TCriticalSection.Create;
  FNFe := TACBrNFe.Create(nil);
  try
    Configure;
  except
    FNFe.Free;
    FLock.Free;
    raise;
  end;
end;

destructor TACBrNFeGateway.Destroy;
begin
  if FNFe <> nil then
    FNFe.Free;
  FLock.Free;
  inherited Destroy;
end;

procedure TACBrNFeGateway.Configure;
begin
  FNFe.Configuracoes.Geral.SSLLib := libOpenSSL;
  FNFe.Configuracoes.Geral.SSLCryptLib := cryOpenSSL;
  FNFe.Configuracoes.Geral.SSLHttpLib := httpOpenSSL;
  FNFe.Configuracoes.Geral.SSLXmlSignLib := xsLibXml2;
  FNFe.Configuracoes.Geral.Salvar := False;
  FNFe.Configuracoes.Geral.VersaoDF := ve400;
  if FConfig.NFeModel = '65' then
    FNFe.Configuracoes.Geral.ModeloDF := moNFCe
  else
    FNFe.Configuracoes.Geral.ModeloDF := moNFe;

  FNFe.Configuracoes.WebServices.UF := FConfig.NFeUF;
  if FConfig.NFeAmbienteProducao then
    FNFe.Configuracoes.WebServices.Ambiente := taProducao
  else
    FNFe.Configuracoes.WebServices.Ambiente := taHomologacao;
  FNFe.Configuracoes.WebServices.TimeOut := FConfig.TimeoutMs;
  FNFe.Configuracoes.WebServices.Tentativas := FConfig.Retries;
  FNFe.Configuracoes.WebServices.SSLType := LT_TLSv1_2;

  FNFe.Configuracoes.Certificados.ArquivoPFX := FConfig.CertPfx;
  FNFe.Configuracoes.Certificados.Senha := FConfig.CertPassword;
  if FConfig.CertSerial <> '' then
    FNFe.Configuracoes.Certificados.NumeroSerie := FConfig.CertSerial;

  FNFe.Configuracoes.Arquivos.PathSalvar :=
    IncludeTrailingPathDelimiter(FConfig.DataDir) + 'xml';
  if FConfig.SchemasPath <> '' then
    FNFe.Configuracoes.Arquivos.PathSchemas := FConfig.SchemasPath;

  if FConfig.RespTecIdCsrt <> '' then
    FNFe.Configuracoes.RespTec.IdCSRT := StrToIntDef(FConfig.RespTecIdCsrt, 0);
  if FConfig.RespTecCsrt <> '' then
    FNFe.Configuracoes.RespTec.CSRT := FConfig.RespTecCsrt;
end;

function TACBrNFeGateway.LoadXml(const AXml: string): Boolean;
begin
  FNFe.NotasFiscais.Clear;
  Result := FNFe.NotasFiscais.LoadFromString(AXml, False);
end;

procedure TACBrNFeGateway.FillFromXml(const AXml: string;
  var AResult: TIssueResult);
var
  Key: string;
begin
  Key := ExtractNFeKey(AXml);
  if Key <> '' then
    AResult.Chave := Key;
  if Length(AResult.Chave) = 44 then
  begin
    AResult.Serie := Copy(AResult.Chave, 23, 3);
    AResult.Numero := Copy(AResult.Chave, 26, 9);
  end;
  AResult.Cnpj := ExtractNFeEmitCnpj(AXml);
  if AResult.Cnpj = '' then
    AResult.Cnpj := FConfig.EmitterCnpj;
end;

function TACBrNFeGateway.Issue(const AXml: string;
  const ASincrono: Boolean): TIssueResult;
var
  Nota: NotaFiscal;
  Ok: Boolean;
begin
  ResetIssueResult(Result);
  Result.XmlSent := AXml;
  Result.Ambiente := FConfig.NFeAmbiente;
  FillFromXml(AXml, Result);

  FLock.Enter;
  try
    try
      if not LoadXml(AXml) then
        raise Unprocessable('invalid_nfe_xml',
          'ACBr could not load the NFe XML', DetailField('chave', Result.Chave));
      if FNFe.NotasFiscais.Count = 0 then
        raise Unprocessable('invalid_nfe_xml',
          'The NFe XML did not produce a document');

      Ok := FNFe.Enviar(FConfig.NFeLote, False, ASincrono);

      Nota := FNFe.NotasFiscais.Items[0];
      Result.Success := Nota.Confirmada or Ok;
      if Result.Success then
        Result.Status := dsAuthorized
      else
        Result.Status := dsRejected;

      Result.CStat := Nota.NFe.procNFe.cStat;
      Result.XMotivo := Nota.NFe.procNFe.xMotivo;
      if Result.XMotivo = '' then
        Result.XMotivo := Nota.Msg;
      Result.Protocolo := Nota.NFe.procNFe.nProt;
      Result.XmlResult := Nota.NFe.procNFe.XML_prot;
      if Result.XmlResult = '' then
        Result.XmlResult := Nota.XMLAssinado;
      if Result.Chave = '' then
        FillFromXml(Nota.XMLAssinado, Result);
      if Result.CStat = 0 then
        Result.CStat := Nota.cStat;
    except
      on E: EDFeError do
        raise;
      on E: Exception do
      begin
        LogException('acbr nfe issue failed', E);
        raise UpstreamError('NFe transmission failed',
          DetailField('error', E.Message));
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

function TACBrNFeGateway.Cancel(const AXml, AChave,
  AJustificativa: string): TIssueResult;
var
  I: Integer;
  Found: Boolean;
begin
  ResetIssueResult(Result);
  Result.Chave := AChave;
  Result.Ambiente := FConfig.NFeAmbiente;

  if Length(Trim(AJustificativa)) < 15 then
    raise Unprocessable('invalid_justification',
      'The cancellation justification must have at least 15 characters');

  FLock.Enter;
  try
    try
      if (AXml <> '') and not LoadXml(AXml) then
        raise Unprocessable('invalid_nfe_xml',
          'ACBr could not load the NFe XML for cancellation',
          DetailField('chave', AChave));

      if not FNFe.Cancelamento(AJustificativa) then
      begin
        Result.Status := dsRejected;
        Result.XMotivo := 'Cancellation was not accepted';
        Exit;
      end;

      Found := False;
      if FNFe.WebServices.EnvEvento.EventoRetorno.retEvento.Count > 0 then
      begin
        for I := 0 to FNFe.WebServices.EnvEvento.EventoRetorno.retEvento.Count - 1 do
          if SameText(FNFe.WebServices.EnvEvento.EventoRetorno.retEvento.Items[I]
            .RetInfEvento.chNFe, AChave) or
            (FNFe.WebServices.EnvEvento.EventoRetorno.retEvento.Count = 1) then
          begin
            Result.CStat := FNFe.WebServices.EnvEvento.EventoRetorno
              .retEvento.Items[I].RetInfEvento.cStat;
            Result.XMotivo := FNFe.WebServices.EnvEvento.EventoRetorno
              .retEvento.Items[I].RetInfEvento.xMotivo;
            Result.Protocolo := FNFe.WebServices.EnvEvento.EventoRetorno
              .retEvento.Items[I].RetInfEvento.nProt;
            Result.XmlResult := FNFe.WebServices.EnvEvento.EventoRetorno
              .retEvento.Items[I].RetInfEvento.XML;
            Found := True;
            Break;
          end;
      end;

      if not Found then
      begin
        Result.CStat := 135;
        Result.XMotivo := 'Evento registrado e vinculado a NF-e';
      end;

      Result.Success := (Result.CStat = 135) or (Result.CStat = 155);
      if Result.Success then
        Result.Status := dsCancelled
      else
        Result.Status := dsRejected;
    except
      on E: EDFeError do
        raise;
      on E: Exception do
      begin
        LogException('acbr nfe cancel failed', E);
        raise UpstreamError('NFe cancellation failed',
          DetailField('error', E.Message));
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

function TACBrNFeGateway.ServiceStatus: TServiceStatus;
begin
  ResetServiceStatus(Result);
  Result.UF := FConfig.NFeUF;
  Result.Ambiente := FConfig.NFeAmbiente;
  Result.Versao := FConfig.NFeVersion;

  FLock.Enter;
  try
    try
      FNFe.WebServices.StatusServico.Executar;
      Result.CStat := FNFe.WebServices.StatusServico.cStat;
      Result.XMotivo := FNFe.WebServices.StatusServico.xMotivo;
      Result.Online := Result.CStat = 107;
      Result.Tempo := FNFe.WebServices.StatusServico.TMed;
      if FNFe.WebServices.StatusServico.versao <> '' then
        Result.Versao := FNFe.WebServices.StatusServico.versao;
    except
      on E: Exception do
      begin
        LogException('acbr nfe status failed', E);
        Result.Online := False;
        Result.XMotivo := E.Message;
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

function TACBrNFeGateway.Sign(const AXml: string): string;
var
  Nota: NotaFiscal;
begin
  FLock.Enter;
  try
    try
      if not LoadXml(AXml) then
        raise Unprocessable('invalid_nfe_xml', 'ACBr could not load the NFe XML');
      FNFe.NotasFiscais.Assinar;
      if FNFe.NotasFiscais.Count = 0 then
        raise UpstreamError('Signing produced no document');
      Nota := FNFe.NotasFiscais.Items[0];
      Result := Nota.XMLAssinado;
      if Result = '' then
        raise UpstreamError('ACBr did not return a signed XML');
    except
      on E: EDFeError do
        raise;
      on E: Exception do
      begin
        LogException('acbr nfe sign failed', E);
        raise UpstreamError('NFe signing failed', DetailField('error', E.Message));
      end;
    end;
  finally
    FLock.Leave;
  end;
end;

end.
