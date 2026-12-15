{ Integração com os componentes do ACBr: monta e configura um TACBrNFe ou
  TACBrNFSeX por operação (cada job usa a sua instância, então workers de
  empresas diferentes rodam em paralelo sem compartilhar estado), lê os dados
  do certificado A1 e envia e-mails. }
unit DFe.ACBr;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson,
  ACBrNFe, ACBrNFSeX, ACBrDFeSSL, ACBrDFe.Conversao, ACBrNFSeXConversao;

type
  TCertInfo = record
    SerialNumber, IssuerName, SubjectName, Thumbprint, CpfCnpj, RazaoSocial: string;
    NotBefore, NotAfter: TDateTime;
  end;

  TMailAttachment = record
    FileName: string;
    Data: RawByteString;
  end;
  TMailAttachments = array of TMailAttachment;

procedure InitACBr;

{ Empresa }
function GetEmpresa(const CpfCnpj: string): TJSONObject;           // 404 se não existe
function EmpresaExists(const CpfCnpj: string): Boolean;
function GetEmpresaConfig(const CpfCnpj, Tipo: string): TJSONObject; // objeto vazio se não configurada
function ResolveAmbiente(const Requested, CpfCnpj, Tipo: string): string;
function LogoFile(const CpfCnpj: string): string;                  // '' se não há logotipo

{ Certificado }
function ReadCertificate(const Pfx: RawByteString; const Senha: string): TCertInfo;
{ OpenSSL/libxml2 num componente do ACBr; A1 da empresa (aberto do banco) }
procedure ConfigSSL(SSL: TDFeSSL);
procedure LoadCertificate(const CpfCnpj: string; out Pfx: RawByteString; out Senha: string);

{ Componentes configurados para a empresa }
function AmbienteFromStr(const S: string): TACBrTipoAmbiente;
function AmbienteToStr(A: TACBrTipoAmbiente): string;
function NewNFe(const CpfCnpj, Ambiente: string; const UF: string = ''): TACBrNFe;
function NewNFSe(const CpfCnpj, Ambiente: string; Nacional: Boolean; CodigoMunicipio: Integer = 0): TACBrNFSeX;
{ Sem empresa/certificado: só para gerar XML, ler XML e PDFs }
function NewNFeOffline: TACBrNFe;
function NewNFSeOffline(Nacional: Boolean; CodigoMunicipio: Integer = 0): TACBrNFSeX;

{ E-mail (SMTP de DFE_SMTP_*) }
function SmtpConfigured: Boolean;
procedure SendMail(Destinatarios: TStrings; const Assunto, Corpo: string; const Anexos: TMailAttachments);

function TempDir: string;

implementation

uses
  DateUtils, StrUtils, ACBrUtil.DateTime, ACBrOpenSSLUtils, ACBrLibXml2Ext, ACBrMail,
  DFe.Utils, DFe.Config, DFe.Db, DFe.Log;

var
  GTempDir: string = '';

function TempDir: string;
begin
  Result := GTempDir;
end;

procedure InitACBr;
begin
  GTempDir := IncludeTrailingPathDelimiter(Config.DataDir) + 'tmp';
  ForceDirectories(GTempDir);
  ForceDirectories(IncludeTrailingPathDelimiter(Config.DataDir) + 'logos');
  if not DirectoryExists(IncludeTrailingPathDelimiter(Config.SchemasDir) + 'NFe') then
    LogWarn('schemas da NF-e não encontrados (validação vai falhar)', ['dir', Config.SchemasDir]);
  // inicializa OpenSSL e libxml2 uma vez, na thread principal
  InitOpenSSL;
  if InitLibXml2Interface then
    xmlInitParser
  else
    LogWarn('libxml2 não carregada (assinatura de XML indisponível)', []);
end;

{ Empresa }

function GetEmpresa(const CpfCnpj: string): TJSONObject;
var
  S: string;
begin
  S := Db.QueryValue('SELECT data FROM empresas WHERE cpf_cnpj = ?', [CpfCnpj], '');
  if S = '' then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + CpfCnpj);
  Result := ParseJSONObject(S);
end;

function EmpresaExists(const CpfCnpj: string): Boolean;
begin
  Result := Db.QueryInt('SELECT count(*) FROM empresas WHERE cpf_cnpj = ?', [CpfCnpj]) > 0;
end;

function GetEmpresaConfig(const CpfCnpj, Tipo: string): TJSONObject;
var
  S: string;
begin
  S := Db.QueryValue('SELECT data FROM empresa_configs WHERE cpf_cnpj = ? AND tipo = ?', [CpfCnpj, Tipo], '');
  if S = '' then
    Result := TJSONObject.Create
  else
    Result := ParseJSONObject(S);
end;

function ResolveAmbiente(const Requested, CpfCnpj, Tipo: string): string;
var
  C: TJSONObject;
begin
  Result := LowerCase(Trim(Requested));
  if Result = '' then
  begin
    C := GetEmpresaConfig(CpfCnpj, Tipo);
    try
      Result := JStr(C, 'ambiente', 'homologacao');
    finally
      C.Free;
    end;
  end;
  if (Result <> 'homologacao') and (Result <> 'producao') then
    raise ApiError(400, 'ambiente_invalido', 'ambiente deve ser "homologacao" ou "producao".');
end;

function LogoFile(const CpfCnpj: string): string;
var
  Row: TJSONObject;
  Ext: string;
begin
  Result := '';
  Row := Db.QueryOne('SELECT content_type, data_b64, updated_at FROM logotipos WHERE cpf_cnpj = ?', [CpfCnpj]);
  if Row = nil then Exit;
  try
    if Pos('jpeg', JStr(Row, 'content_type')) > 0 then Ext := '.jpg' else Ext := '.png';
    Result := IncludeTrailingPathDelimiter(Config.DataDir) + 'logos' + PathDelim +
      CpfCnpj + '-' + SHA256Hex(JStr(Row, 'updated_at')) + Ext;
    if not FileExists(Result) then
      WriteFileText(Result, Base64Decode(JStr(Row, 'data_b64')));
  finally
    Row.Free;
  end;
end;

{ Certificado }

procedure ConfigSSL(SSL: TDFeSSL);
begin
  SSL.SSLCryptLib := cryOpenSSL;
  SSL.SSLHttpLib := httpOpenSSL;
  SSL.SSLXmlSignLib := xsLibXml2;
end;

function ReadCertificate(const Pfx: RawByteString; const Senha: string): TCertInfo;
var
  SSL: TDFeSSL;
begin
  SSL := TDFeSSL.Create;
  try
    ConfigSSL(SSL);
    SSL.DadosPFX := Pfx;
    SSL.Senha := Senha;
    try
      SSL.CarregarCertificado;
    except
      on E: Exception do
        raise ApiError(400, 'certificado_invalido', 'Não foi possível abrir o certificado (arquivo ou senha inválidos): ' + E.Message);
    end;
    Result.SerialNumber := SSL.DadosCertificado.NumeroSerie;
    Result.IssuerName := SSL.DadosCertificado.IssuerName;
    Result.SubjectName := SSL.DadosCertificado.SubjectName;
    Result.Thumbprint := SSL.DadosCertificado.ThumbPrint;
    Result.CpfCnpj := NormalizeDoc(SSL.DadosCertificado.CNPJ);
    Result.RazaoSocial := SSL.DadosCertificado.RazaoSocial;
    Result.NotBefore := SSL.DadosCertificado.DataInicioValidade;
    Result.NotAfter := SSL.DadosCertificado.DataVenc;
  finally
    SSL.Free;
  end;
end;

procedure LoadCertificate(const CpfCnpj: string; out Pfx: RawByteString; out Senha: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT pfx_sealed, senha_sealed, not_valid_after FROM certificados WHERE cpf_cnpj = ?', [CpfCnpj]);
  if Row = nil then
    raise ApiError(400, 'certificado_nao_cadastrado', 'A empresa ' + CpfCnpj + ' não tem certificado digital cadastrado.');
  try
    if ISOToDateTime(JStr(Row, 'not_valid_after'), MaxDateTime) < Now then
      raise ApiError(400, 'certificado_vencido', 'O certificado digital da empresa ' + CpfCnpj + ' está vencido.');
    Pfx := Unseal(JStr(Row, 'pfx_sealed'));
    Senha := Unseal(JStr(Row, 'senha_sealed'));
  finally
    Row.Free;
  end;
end;

{ Componentes }

function AmbienteFromStr(const S: string): TACBrTipoAmbiente;
begin
  if LowerCase(S) = 'producao' then
    Result := taProducao
  else
    Result := taHomologacao;
end;

function AmbienteToStr(A: TACBrTipoAmbiente): string;
begin
  if A = taProducao then Result := 'producao' else Result := 'homologacao';
end;

function NewNFeOffline: TACBrNFe;
begin
  Result := TACBrNFe.Create(nil);
  with Result.Configuracoes do
  begin
    Geral.SSLLib := libOpenSSL;
    Geral.SSLCryptLib := cryOpenSSL;
    Geral.SSLHttpLib := httpOpenSSL;
    Geral.SSLXmlSignLib := xsLibXml2;
    Geral.Salvar := False;
    Geral.ExibirErroSchema := True;
    Geral.FormatoAlerta := 'TAG:%TAGNIVEL% ID:%ID%/%TAG%(%DESCRICAO%) - %MSG%.';
    Arquivos.Salvar := False;
    Arquivos.SalvarEvento := False;
    Arquivos.PathSchemas := IncludeTrailingPathDelimiter(Config.SchemasDir) + 'NFe';
    Arquivos.PathSalvar := TempDir;
    WebServices.Salvar := False;
    WebServices.TimeOut := Config.WsTimeoutMs;
    WebServices.Tentativas := 5;
    WebServices.AjustaAguardaConsultaRet := True;
    if Config.RespTecCSRT <> '' then
    begin
      RespTec.IdCSRT := Config.RespTecIdCSRT;
      RespTec.CSRT := Config.RespTecCSRT;
    end;
  end;
end;

function NewNFe(const CpfCnpj, Ambiente: string; const UF: string): TACBrNFe;
var
  Pfx: RawByteString;
  Senha, EmpUF: string;
  Emp: TJSONObject;
begin
  LoadCertificate(CpfCnpj, Pfx, Senha);
  EmpUF := UF;
  if EmpUF = '' then
  begin
    Emp := GetEmpresa(CpfCnpj);
    try
      EmpUF := UpperCase(JStr(JObj(Emp, 'endereco'), 'uf'));
    finally
      Emp.Free;
    end;
  end;
  if EmpUF = '' then
    raise ApiError(400, 'empresa_sem_uf', 'Informe endereco.uf no cadastro da empresa ' + CpfCnpj + '.');
  Result := NewNFeOffline;
  try
    Result.Configuracoes.Certificados.DadosPFX := Pfx;
    Result.Configuracoes.Certificados.Senha := Senha;
    Result.Configuracoes.WebServices.UF := EmpUF;
    // dhEmi/dhEvento com o fuso da UF do emitente, não o do servidor
    Result.Configuracoes.WebServices.TimeZoneConf.ModoDeteccao := tzPCN;
    Result.Configuracoes.WebServices.Ambiente := AmbienteFromStr(Ambiente);
  except
    Result.Free;
    raise;
  end;
end;

function NewNFSeOffline(Nacional: Boolean; CodigoMunicipio: Integer): TACBrNFSeX;
begin
  Result := TACBrNFSeX.Create(nil);
  with Result.Configuracoes do
  begin
    Geral.SSLLib := libOpenSSL;
    Geral.SSLCryptLib := cryOpenSSL;
    Geral.SSLHttpLib := httpOpenSSL;
    Geral.SSLXmlSignLib := xsLibXml2;
    Geral.Salvar := False;
    Geral.ExibirErroSchema := True;
    Geral.FormatoAlerta := 'TAG:%TAGNIVEL% ID:%ID%/%TAG%(%DESCRICAO%) - %MSG%.';
    Arquivos.Salvar := False;
    Arquivos.PathSchemas := IncludeTrailingPathDelimiter(Config.SchemasDir) + 'NFSe';
    Arquivos.PathSalvar := TempDir;
    Arquivos.PathGer := TempDir;
    if Config.NFSeIniDir <> '' then
      Arquivos.IniServicos := IncludeTrailingPathDelimiter(Config.NFSeIniDir) + 'ACBrNFSeXServicos.ini';
    WebServices.Salvar := False;
    WebServices.TimeOut := Config.WsTimeoutMs;
    WebServices.Tentativas := 5;
    Geral.ConsultaLoteAposEnvio := True;
    Geral.ConsultaAposCancelar := True;
    if Nacional then
    begin
      if Config.NFSeNacionalVersao = '1.00' then
        Geral.LayoutNFSe := lnfsPadraoNacionalv1
      else
        Geral.LayoutNFSe := lnfsPadraoNacionalv101;
    end
    else
      Geral.LayoutNFSe := lnfsProvedor;
    if CodigoMunicipio > 0 then
      Geral.CodigoMunicipio := CodigoMunicipio
    else if Nacional then
      Geral.CodigoMunicipio := 3550308; // qualquer município: o padrão nacional ignora
  end;
end;

function NewNFSe(const CpfCnpj, Ambiente: string; Nacional: Boolean; CodigoMunicipio: Integer): TACBrNFSeX;
var
  Pfx: RawByteString;
  Senha: string;
  Emp, Cfg, End_, Pref: TJSONObject;
  CodMun: Integer;
begin
  Emp := GetEmpresa(CpfCnpj);
  Cfg := GetEmpresaConfig(CpfCnpj, 'nfse');
  try
    End_ := JObj(Emp, 'endereco');
    CodMun := CodigoMunicipio;
    if CodMun = 0 then
      CodMun := StrToIntDef(JStr(End_, 'codigo_municipio'), 0);
    if CodMun = 0 then
      raise ApiError(400, 'empresa_sem_municipio', 'Informe endereco.codigo_municipio no cadastro da empresa ' + CpfCnpj + '.');
    Result := NewNFSeOffline(Nacional, CodMun);
    try
      // certificado: obrigatório no padrão nacional; nas prefeituras depende do provedor
      if Db.QueryInt('SELECT count(*) FROM certificados WHERE cpf_cnpj = ?', [CpfCnpj]) > 0 then
      begin
        LoadCertificate(CpfCnpj, Pfx, Senha);
        Result.Configuracoes.Certificados.DadosPFX := Pfx;
        Result.Configuracoes.Certificados.Senha := Senha;
      end
      else if Nacional or Result.Configuracoes.Geral.Autenticacao.RequerCertificado then
        LoadCertificate(CpfCnpj, Pfx, Senha); // levanta o erro de certificado ausente
      Result.Configuracoes.WebServices.Ambiente := AmbienteFromStr(Ambiente);
      Result.Configuracoes.WebServices.UF := UpperCase(JStr(End_, 'uf'));
      with Result.Configuracoes.Geral.Emitente do
      begin
        CNPJ := CpfCnpj;
        InscMun := OnlyDigits(JStr(Emp, 'inscricao_municipal'));
        RazSocial := JStr(Emp, 'nome_razao_social');
        Pref := JObj(Cfg, 'prefeitura');
        if Pref <> nil then
        begin
          WSUser := JStr(Pref, 'login');
          if JStr(Pref, 'senha') <> '' then WSSenha := Unseal(JStr(Pref, 'senha'));
          if JStr(Pref, 'token') <> '' then
          begin
            WSChaveAcesso := Unseal(JStr(Pref, 'token'));
            WSChaveAutoriz := WSChaveAcesso;
          end;
        end;
        DadosEmitente.NomeFantasia := JStr(Emp, 'nome_fantasia');
        DadosEmitente.InscricaoEstadual := JStr(Emp, 'inscricao_estadual');
        DadosEmitente.Endereco := JStr(End_, 'logradouro');
        DadosEmitente.Numero := JStr(End_, 'numero');
        DadosEmitente.Complemento := JStr(End_, 'complemento');
        DadosEmitente.Bairro := JStr(End_, 'bairro');
        DadosEmitente.CEP := OnlyDigits(JStr(End_, 'cep'));
        DadosEmitente.Municipio := JStr(End_, 'cidade');
        DadosEmitente.UF := UpperCase(JStr(End_, 'uf'));
        DadosEmitente.CodigoMunicipio := JStr(End_, 'codigo_municipio');
        DadosEmitente.Telefone := OnlyDigits(JStr(Emp, 'fone'));
        DadosEmitente.Email := JStr(Emp, 'email');
      end;
    except
      Result.Free;
      raise;
    end;
  finally
    Emp.Free;
    Cfg.Free;
  end;
end;

{ E-mail }

function SmtpConfigured: Boolean;
begin
  Result := (Config.SmtpHost <> '') and (Config.SmtpFrom <> '');
end;

procedure SendMail(Destinatarios: TStrings; const Assunto, Corpo: string; const Anexos: TMailAttachments);
var
  M: TACBrMail;
  I: Integer;
  Streams: TList;
  S: TStringStream;
begin
  if not SmtpConfigured then
    raise ApiError(400, 'smtp_nao_configurado', 'Envio de e-mail indisponível: configure DFE_SMTP_HOST e DFE_SMTP_FROM.');
  M := TACBrMail.Create(nil);
  Streams := TList.Create;
  try
    M.Host := Config.SmtpHost;
    M.Port := IntToStr(Config.SmtpPort);
    M.Username := Config.SmtpUser;
    M.Password := Config.SmtpPass;
    M.SetSSL := Config.SmtpSSL;
    M.SetTLS := Config.SmtpTLS;
    M.From := Config.SmtpFrom;
    M.FromName := Config.SmtpFromName;
    M.Subject := Assunto;
    M.IsHTML := False;
    M.AltBody.Text := Corpo; // no ACBrMail o texto puro vai no AltBody (Body é o HTML)
    for I := 0 to Destinatarios.Count - 1 do
      if Trim(Destinatarios[I]) <> '' then
        M.AddAddress(Trim(Destinatarios[I]));
    for I := 0 to High(Anexos) do
    begin
      S := TStringStream.Create(Anexos[I].Data);
      Streams.Add(S);
      M.AddAttachment(S, Anexos[I].FileName, adAttachment);
    end;
    M.Send(False);
  finally
    for I := 0 to Streams.Count - 1 do
      TObject(Streams[I]).Free;
    Streams.Free;
    M.Free;
  end;
end;

end.
