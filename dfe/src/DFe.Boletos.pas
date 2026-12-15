{ Boletos: registro, consulta, baixa e alteração pelas APIs dos bancos (ACBrBoleto).

  Contas de cobrança (convênios) ficam por empresa, com as credenciais da API do
  banco cifradas. Cada operação com o banco é um comando (boleto_comandos) que
  roda na fila, um por empresa de cada vez, como as notas: o POST espera até
  DFE_SYNC_WAIT_MS e devolve o estado em que estiver.

  A API pública do ACBr não tem boletos: os caminhos e formatos daqui são próprios,
  no mesmo estilo (snake_case, listas com @count/data, erros no formato "error" da ACBr API). }
unit DFe.Boletos;

{$mode objfpc}{$H+}

interface

procedure RegisterBoletoRoutes;

implementation

uses
  Classes, SysUtils, DateUtils, StrUtils, Math, TypInfo, fpjson,
  ACBrBoleto, ACBrBoletoConversao, ACBrBoletoFPDF, ACBrBoletoRetorno, ACBrPIXBase,
  ACBrUtil.FilesIO,
  DFe.Utils, DFe.Config, DFe.Db, DFe.Http, DFe.Api, DFe.Log, DFe.Jobs, DFe.ACBr, DFe.Email;

const
  MaxAttempts = 5;

type
  TBancoInfo = record
    Codigo: string;            // o que a API recebe em "banco"
    Nome: string;
    Tipo: TACBrTipoCobranca;
    Versao: string;            // VersaoDF do ACBr (qual API do banco)
    NossoNumeroBanco: Boolean; // o banco gera o nosso número
  end;

const
  // Bancos com registro por API/webservice no ACBrBoleto (ACBrBoletoWS.pas)
  Bancos: array[0..18] of TBancoInfo = (
    (Codigo: 'banco_do_brasil';    Nome: 'Banco do Brasil (API Cobrança)'; Tipo: cobBancoDoBrasilAPI; Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'banco_do_brasil_ws'; Nome: 'Banco do Brasil (webservice)';   Tipo: cobBancoDoBrasilWS;  Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'itau';               Nome: 'Itaú (API Cobrança v2)';         Tipo: cobItau;             Versao: 'V2'; NossoNumeroBanco: False),
    (Codigo: 'santander';          Nome: 'Santander (API v1)';             Tipo: cobSantander;        Versao: 'V1'; NossoNumeroBanco: False),
    (Codigo: 'bradesco';           Nome: 'Bradesco (API)';                 Tipo: cobBradesco;         Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'caixa';              Nome: 'Caixa Econômica Federal';        Tipo: cobCaixaEconomica;   Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'sicoob';             Nome: 'Sicoob (API v3)';                Tipo: cobBancoSicoob;      Versao: 'V3'; NossoNumeroBanco: False),
    (Codigo: 'sicredi';            Nome: 'Sicredi (API v2)';               Tipo: cobSicred;           Versao: 'V2'; NossoNumeroBanco: True),
    (Codigo: 'inter';              Nome: 'Banco Inter (API)';              Tipo: cobBancoInter;       Versao: '';   NossoNumeroBanco: True),
    (Codigo: 'safra';              Nome: 'Banco Safra';                    Tipo: cobBancoSafra;       Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'c6';                 Nome: 'C6 Bank (API v2)';               Tipo: cobBancoC6;          Versao: 'V2'; NossoNumeroBanco: False),
    (Codigo: 'cresol';             Nome: 'Cresol';                         Tipo: cobBancoCresol;      Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'banrisul';           Nome: 'Banrisul';                       Tipo: cobBanrisul;         Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'cora';               Nome: 'Cora';                           Tipo: cobBancoCora;        Versao: '';   NossoNumeroBanco: True),
    (Codigo: 'btg';                Nome: 'BTG Pactual';                    Tipo: cobBTGPactual;       Versao: '';   NossoNumeroBanco: True),
    (Codigo: 'asaas';              Nome: 'Asaas';                          Tipo: cobBancoAsaas;       Versao: '';   NossoNumeroBanco: True),
    (Codigo: 'sisprime';           Nome: 'Sisprime (API)';                 Tipo: cobBancoSisprimeAPI; Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'credisis';           Nome: 'CrediSIS';                       Tipo: cobCrediSIS;         Versao: '';   NossoNumeroBanco: False),
    (Codigo: 'pensebank';          Nome: 'PenseBank (API)';                Tipo: cobPenseBankAPI;     Versao: '';   NossoNumeroBanco: False)
  );

{ ---------- bancos ---------- }

function FindBanco(const Codigo: string; out Info: TBancoInfo): Boolean;
var
  I: Integer;
begin
  for I := Low(Bancos) to High(Bancos) do
    if SameText(Bancos[I].Codigo, Codigo) then
    begin
      Info := Bancos[I];
      Exit(True);
    end;
  Result := False;
end;

function BancoOf(Conta: TJSONObject): TBancoInfo;
begin
  if not FindBanco(JStr(Conta, 'banco'), Result) then
    raise ApiError(400, 'banco_invalido', 'Banco não suportado: ' + JStr(Conta, 'banco'));
end;

procedure HandleBancos(Req: THttpRequest; Res: THttpResponse);
var
  A: TJSONArray;
  O, R: TJSONObject;
  I: Integer;
  B: TACBrBoleto;
begin
  A := TJSONArray.Create;
  B := TACBrBoleto.Create(nil);
  try
    for I := Low(Bancos) to High(Bancos) do
    begin
      O := TJSONObject.Create;
      O.Strings['codigo'] := Bancos[I].Codigo;
      O.Strings['nome'] := Bancos[I].Nome;
      B.Banco.TipoCobranca := Bancos[I].Tipo;
      O.Strings['numero'] := Format('%.3d', [B.Banco.Numero]);
      O.Booleans['nosso_numero_pelo_banco'] := Bancos[I].NossoNumeroBanco;
      A.Add(O);
    end;
  finally
    B.Free;
  end;
  R := TJSONObject.Create;
  R.Integers['@count'] := A.Count;
  R.Add('data', A);
  Res.SendJSON(R);
end;

{ ---------- token OAuth do banco em memória (os bancos limitam pedidos de token) ---------- }

type
  TTokenHook = class
    Key: string;
    procedure Antes(var AToken: String; var AValidadeToken: TDateTime);
    procedure Depois(const AToken: String; const AValidadeToken: TDateTime);
  end;

var
  Tokens: TStringList = nil;   // chave=token#9validade
  TokensLock: TRTLCriticalSection;

procedure TTokenHook.Antes(var AToken: String; var AValidadeToken: TDateTime);
var
  V: string;
  P: Integer;
  Exp: TDateTime;
begin
  EnterCriticalSection(TokensLock);
  try
    V := Tokens.Values[Key];
  finally
    LeaveCriticalSection(TokensLock);
  end;
  P := Pos(#9, V);
  if P = 0 then Exit;
  Exp := StrToFloatDef(Copy(V, P + 1, MaxInt), 0, FormatSettings);
  if Exp > IncSecond(Now, 60) then
  begin
    AToken := Copy(V, 1, P - 1);
    AValidadeToken := Exp;
  end;
end;

procedure TTokenHook.Depois(const AToken: String; const AValidadeToken: TDateTime);
begin
  if (AToken = '') or (AValidadeToken <= Now) then Exit;
  EnterCriticalSection(TokensLock);
  try
    Tokens.Values[Key] := AToken + #9 + FloatToStr(AValidadeToken, FormatSettings);
  finally
    LeaveCriticalSection(TokensLock);
  end;
end;

procedure ForgetToken(const Key: string);
var
  I: Integer;
begin
  EnterCriticalSection(TokensLock);
  try
    I := Tokens.IndexOfName(Key);
    if I >= 0 then Tokens.Delete(I);
  finally
    LeaveCriticalSection(TokensLock);
  end;
end;

{ ---------- contas de cobrança ---------- }

function GetContaRow(const Id: string; const CpfCnpj: string = ''): TJSONObject;
begin
  Result := Db.QueryOne('SELECT * FROM contas_cobranca WHERE id = ?', [Id]);
  if (Result <> nil) and (CpfCnpj <> '') and (JStr(Result, 'cpf_cnpj') <> CpfCnpj) then
    FreeAndNil(Result);
  if Result = nil then
    raise ApiError(404, 'conta_nao_encontrada', 'Conta de cobrança não encontrada: ' + Id);
end;

function TokenKey(Row: TJSONObject): string;
begin
  Result := JStr(Row, 'id') + ':' + JStr(Row, 'ambiente') + ':' + JStr(Row, 'updated_at');
end;

function ContaJSON(Row: TJSONObject): TJSONObject;
var
  Data, Sec, Cred, NN: TJSONObject;
  Info: TBancoInfo;
begin
  Data := ParseJSONObject(JStr(Row, 'data', '{}'));
  Sec := nil;
  try
    if JStr(Row, 'segredos') <> '' then
      Sec := ParseJSONObject(Unseal(JStr(Row, 'segredos')))
    else
      Sec := TJSONObject.Create;
    Result := TJSONObject(Data.Clone);
    Result.Strings['id'] := JStr(Row, 'id');
    Result.Strings['cpf_cnpj'] := JStr(Row, 'cpf_cnpj');
    Result.Strings['banco'] := JStr(Row, 'banco');
    if FindBanco(JStr(Row, 'banco'), Info) then
      Result.Strings['banco_nome'] := Info.Nome;
    Result.Strings['ambiente'] := JStr(Row, 'ambiente');
    Result.Booleans['ativa'] := JInt(Row, 'ativa', 1) = 1;
    // credenciais: o que não é segredo volta; o segredo, só se existe
    Cred := JObj(Result, 'credenciais');
    if Cred = nil then
    begin
      Cred := TJSONObject.Create;
      Result.Add('credenciais', Cred);
    end;
    Cred.Booleans['client_secret'] := JStr(Sec, 'client_secret') <> '';
    Cred.Booleans['key_user'] := JStr(Sec, 'key_user') <> '';
    Cred.Booleans['certificado'] := JStr(Sec, 'certificado') <> '';
    Cred.Booleans['chave_privada'] := JStr(Sec, 'chave_privada') <> '';
    Cred.Booleans['pfx'] := JStr(Sec, 'pfx') <> '';
    NN := JObj(Result, 'nosso_numero');
    if NN = nil then
    begin
      NN := TJSONObject.Create;
      Result.Add('nosso_numero', NN);
    end;
    NN.Int64s['proximo'] := JInt(Row, 'nosso_numero_proximo', 1);
    Result.Strings['created_at'] := JStr(Row, 'created_at');
    Result.Strings['updated_at'] := JStr(Row, 'updated_at');
  finally
    Data.Free;
    Sec.Free;
  end;
end;

function AmbienteWS(const S: string): TTipoAmbienteWS;
begin
  if S = 'producao' then Result := tawsProducao
  else if S = 'sandbox' then Result := tawsSandBox
  else Result := tawsHomologacao;
end;

function Pessoa(const Doc: string): TACBrPessoa;
begin
  if Length(OnlyDigits(Doc)) = 11 then Result := pFisica else Result := pJuridica;
end;

{ ACBrBoleto montado para a conta: cedente da empresa, conta e, com WithSecrets, as credenciais }
function NewBoleto(Conta: TJSONObject; WithSecrets: Boolean; out Hook: TTokenHook): TACBrBoleto;
var
  Info: TBancoInfo;
  Data, Sec, Emp, En, Cred, PixCfg: TJSONObject;
  PfxData: RawByteString;
  PfxSenha: string;
  UseCert: Boolean;
begin
  Hook := nil;
  Info := BancoOf(Conta);
  Data := ParseJSONObject(JStr(Conta, 'data', '{}'));
  Sec := nil;
  Emp := GetEmpresa(JStr(Conta, 'cpf_cnpj'));
  Result := TACBrBoleto.Create(nil);
  try
    try
      Result.Banco.TipoCobranca := Info.Tipo;
      Result.Configuracoes.Arquivos.LogNivel := logNenhum;
      Result.Configuracoes.Arquivos.PathGravarRegistro := TempDir;
      ConfigSSL(Result.Configuracoes.WebService);
      Result.Configuracoes.WebService.Ambiente := AmbienteWS(JStr(Conta, 'ambiente'));
      Result.Configuracoes.WebService.VersaoDF := IfThen(JStr(Data, 'versao_api') <> '', JStr(Data, 'versao_api'), Info.Versao);
      Result.Configuracoes.WebService.TimeOut := Config.WsTimeoutMs;
      if JStr(Data, 'local_pagamento') <> '' then
        Result.Banco.LocalPagamento := JStr(Data, 'local_pagamento');

      with Result.Cedente do
      begin
        Nome := JStr(Emp, 'nome_razao_social');
        FantasiaCedente := JStr(Emp, 'nome_fantasia');
        CNPJCPF := JStr(Emp, 'cpf_cnpj');
        TipoInscricao := Pessoa(JStr(Emp, 'cpf_cnpj'));
        En := JObj(Emp, 'endereco');
        Logradouro := JStr(En, 'logradouro');
        NumeroRes := JStr(En, 'numero');
        Complemento := JStr(En, 'complemento');
        Bairro := JStr(En, 'bairro');
        Cidade := JStr(En, 'cidade');
        UF := JStr(En, 'uf');
        CEP := OnlyDigits(JStr(En, 'cep'));
        Telefone := OnlyDigits(JStr(Emp, 'fone'));
        Agencia := JStr(Data, 'agencia');
        AgenciaDigito := JStr(Data, 'agencia_digito');
        Conta := JStr(Data, 'conta');
        ContaDigito := JStr(Data, 'conta_digito');
        DigitoVerificadorAgenciaConta := JStr(Data, 'digito_agencia_conta');
        Convenio := JStr(Data, 'convenio');
        Modalidade := JStr(Data, 'modalidade');
        CodigoCedente := JStr(Data, 'codigo_beneficiario');
        CodigoTransmissao := JStr(Data, 'codigo_transmissao');
        Operacao := JStr(Data, 'operacao');
        case JStr(Data, 'tipo_carteira', 'registrada') of
          'simples': TipoCarteira := tctSimples;
          'eletronica': TipoCarteira := tctEletronica;
        else
          TipoCarteira := tctRegistrada;
        end;
        if JStr(Data, 'responsavel_emissao') = 'banco' then
          ResponEmissao := tbBancoEmite
        else
          ResponEmissao := tbCliEmite;
        PixCfg := JObj(Data, 'pix');
        if (PixCfg <> nil) and (JStr(PixCfg, 'chave') <> '') then
        begin
          PIX.Chave := JStr(PixCfg, 'chave');
          case JStr(PixCfg, 'tipo') of
            'cpf': PIX.TipoChavePIX := tchCPF;
            'cnpj': PIX.TipoChavePIX := tchCNPJ;
            'email': PIX.TipoChavePIX := tchEmail;
            'celular': PIX.TipoChavePIX := tchCelular;
          else
            PIX.TipoChavePIX := tchAleatoria;
          end;
        end;
        CedenteWS.IndicadorPix := JBool(Data, 'indicador_pix', False);
      end;

      if WithSecrets then
      begin
        if JStr(Conta, 'segredos') <> '' then
          Sec := ParseJSONObject(Unseal(JStr(Conta, 'segredos')))
        else
          Sec := TJSONObject.Create;
        Cred := JObj(Data, 'credenciais');
        with Result.Cedente.CedenteWS do
        begin
          ClientID := JStr(Cred, 'client_id');
          ClientSecret := JStr(Sec, 'client_secret');
          KeyUser := JStr(Sec, 'key_user');
          Scope := JStr(Cred, 'scope');
        end;
        UseCert := False;
        with Result.Configuracoes.WebService do
        begin
          if JBool(Cred, 'usar_certificado_empresa', False) then
          begin
            LoadCertificate(JStr(Conta, 'cpf_cnpj'), PfxData, PfxSenha);
            DadosPFX := PfxData;
            Senha := PfxSenha;
            UseCert := True;
          end
          else if JStr(Sec, 'pfx') <> '' then
          begin
            DadosPFX := Base64Decode(JStr(Sec, 'pfx'));
            Senha := JStr(Sec, 'senha_pfx');
            UseCert := True;
          end;
          if JStr(Sec, 'certificado') <> '' then
          begin
            Certificado := JStr(Sec, 'certificado');
            ChavePrivada := JStr(Sec, 'chave_privada');
            UseCert := True;
          end;
          UseCertificateHTTP := UseCert;
        end;
        Hook := TTokenHook.Create;
        Hook.Key := TokenKey(Conta);
        Result.OnAntesAutenticar := @Hook.Antes;
        Result.OnDepoisAutenticar := @Hook.Depois;
      end;
    except
      FreeAndNil(Hook);
      FreeAndNil(Result);
      raise;
    end;
  finally
    Data.Free;
    Sec.Free;
    Emp.Free;
  end;
end;

{ Lê a conta do corpo; segredos novos substituem, omitidos ficam os anteriores }
procedure ReadConta(B: TJSONObject; Old: TJSONObject; out Banco, Amb, DataJSON, SecSealed: string);
const
  SecretKeys: array[0..5] of string = ('client_secret', 'key_user', 'certificado', 'chave_privada', 'pfx', 'senha_pfx');
var
  Data, Cred, OldSec, Sec: TJSONObject;
  Info: TBancoInfo;
  I: Integer;
  K: string;
const
  NaoGuardar: array[0..7] of string = ('id', 'cpf_cnpj', 'banco', 'banco_nome', 'ambiente', 'ativa', 'created_at', 'updated_at');
begin
  Banco := LowerCase(JStr(B, 'banco'));
  if (Banco = '') and (Old <> nil) then Banco := JStr(Old, 'banco');
  if not FindBanco(Banco, Info) then
    raise ApiError(400, 'validacao', 'Informe "banco" (veja GET /boletos/bancos): ' + Banco);
  Amb := JStr(B, 'ambiente');
  if (Amb = '') and (Old <> nil) then Amb := JStr(Old, 'ambiente');
  if Amb = '' then Amb := 'homologacao';
  if not AnsiMatchStr(Amb, ['homologacao', 'producao', 'sandbox']) then
    raise ApiError(400, 'validacao', 'ambiente deve ser homologacao, producao ou sandbox.');

  Data := TJSONObject(B.Clone);
  OldSec := nil;
  Sec := TJSONObject.Create;
  try
    for I := Low(NaoGuardar) to High(NaoGuardar) do
      if Data.IndexOfName(NaoGuardar[I]) >= 0 then Data.Delete(NaoGuardar[I]);
    if (Old <> nil) and (JStr(Old, 'segredos') <> '') then
      OldSec := ParseJSONObject(Unseal(JStr(Old, 'segredos')))
    else
      OldSec := TJSONObject.Create;
    Cred := JObj(Data, 'credenciais');
    if Cred = nil then
    begin
      Cred := TJSONObject.Create;
      Data.Add('credenciais', Cred);
    end;
    for I := Low(SecretKeys) to High(SecretKeys) do
    begin
      K := SecretKeys[I];
      if (Cred.IndexOfName(K) >= 0) and (Cred.Elements[K].JSONType = jtString) then
      begin
        if Cred.Strings[K] <> '' then Sec.Strings[K] := Cred.Strings[K];
      end
      else if JStr(OldSec, K) <> '' then
        Sec.Strings[K] := JStr(OldSec, K);
      if Cred.IndexOfName(K) >= 0 then Cred.Delete(K);
    end;
    if (JStr(Sec, 'pfx') <> '') and (Base64Decode(JStr(Sec, 'pfx')) = '') then
      raise ApiError(400, 'validacao', 'credenciais.pfx deve vir em base64.');
    if (JStr(Sec, 'certificado') <> '') <> (JStr(Sec, 'chave_privada') <> '') then
      raise ApiError(400, 'validacao', 'credenciais.certificado e credenciais.chave_privada (PEM) vão juntos.');
    if JStr(Sec, 'pfx') <> '' then
      ReadCertificate(Base64Decode(JStr(Sec, 'pfx')), JStr(Sec, 'senha_pfx')); // 400 se não abrir
    // o contador do nosso número fica na coluna própria
    if JObj(Data, 'nosso_numero') <> nil then
      JObj(Data, 'nosso_numero').Delete('proximo');
    DataJSON := Data.AsJSON;
    if Sec.Count > 0 then SecSealed := Seal(Sec.AsJSON) else SecSealed := '';
  finally
    Data.Free;
    OldSec.Free;
    Sec.Free;
  end;
end;

{ Confere a conta com o próprio ACBr (dados obrigatórios do banco) }
procedure ValidarConta(const CpfCnpj, Banco, Amb, DataJSON: string);
var
  Row: TJSONObject;
  B: TACBrBoleto;
  Hook: TTokenHook;
begin
  Row := TJSONObject.Create;
  try
    Row.Strings['cpf_cnpj'] := CpfCnpj;
    Row.Strings['banco'] := Banco;
    Row.Strings['ambiente'] := Amb;
    Row.Strings['data'] := DataJSON;
    B := NewBoleto(Row, False, Hook);
    try
      try
        B.ChecarDadosObrigatorios;
      except
        on E: EApiError do raise;
        on E: Exception do
          raise ApiError(400, 'validacao', 'Dados da conta incompletos para o banco: ' + FixText(E.Message));
      end;
    finally
      B.Free;
    end;
  finally
    Row.Free;
  end;
end;

procedure HandleContasList(Req: THttpRequest; Res: THttpResponse);
var
  Doc: string;
  Rows, Items: TJSONArray;
  I: Integer;
  R: TJSONObject;
begin
  Doc := NormalizeDoc(Req.Param('cpf_cnpj'));
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc);
  Rows := Db.Query('SELECT * FROM contas_cobranca WHERE cpf_cnpj = ? ORDER BY created_at', [Doc]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(ContaJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  R := TJSONObject.Create;
  R.Integers['@count'] := Items.Count;
  R.Add('data', Items);
  Res.SendJSON(R);
end;

procedure SendConta(Res: THttpResponse; const Id: string; Status: Integer = 200);
var
  Row: TJSONObject;
begin
  Row := GetContaRow(Id);
  try
    Res.SendJSON(ContaJSON(Row), Status);
  finally
    Row.Free;
  end;
end;

procedure HandleContaCreate(Req: THttpRequest; Res: THttpResponse);
var
  Doc, Id, Banco, Amb, Data, Sec: string;
  B: TJSONObject;
begin
  Doc := NormalizeDoc(Req.Param('cpf_cnpj'));
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc);
  B := Req.JSON;
  if B = nil then raise ApiError(400, 'validacao', 'Corpo JSON obrigatório.');
  ReadConta(B, nil, Banco, Amb, Data, Sec);
  ValidarConta(Doc, Banco, Amb, Data);
  Id := NewId('cc');
  Db.Exec('INSERT INTO contas_cobranca (id, cpf_cnpj, nome, banco, ambiente, ativa, data, segredos, nosso_numero_proximo, ' +
    'created_at, updated_at) VALUES (?, ?, NULLIF(?, ''''), ?, ?, 1, ?, NULLIF(?, ''''), ?, ?, ?)',
    [Id, Doc, JStr(B, 'nome'), Banco, Amb, Data, Sec, Max(Int64(1), JInt(JObj(B, 'nosso_numero'), 'proximo', 1)), NowISO, NowISO]);
  LogInfo('conta de cobrança criada', ['id', Id, 'cpf_cnpj', Doc, 'banco', Banco]);
  SendConta(Res, Id, 201);
end;

procedure HandleContaGet(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetContaRow(Req.Param('id'), NormalizeDoc(Req.Param('cpf_cnpj')));
  try
    Res.SendJSON(ContaJSON(Row));
  finally
    Row.Free;
  end;
end;

procedure HandleContaUpdate(Req: THttpRequest; Res: THttpResponse);
var
  Row, B, NN: TJSONObject;
  Banco, Amb, Data, Sec: string;
  Proximo: Int64;
begin
  Row := GetContaRow(Req.Param('id'), NormalizeDoc(Req.Param('cpf_cnpj')));
  try
    B := Req.JSON;
    if B = nil then raise ApiError(400, 'validacao', 'Corpo JSON obrigatório.');
    ReadConta(B, Row, Banco, Amb, Data, Sec);
    ValidarConta(JStr(Row, 'cpf_cnpj'), Banco, Amb, Data);
    // nosso_numero.proximo só muda se vier informado; nunca para um número já usado nesta conta
    Proximo := 0;
    NN := JObj(B, 'nosso_numero');
    if (NN <> nil) and JHas(NN, 'proximo') then
    begin
      Proximo := Max(Int64(1), JInt(NN, 'proximo', 1));
      if Db.QueryInt('SELECT count(*) FROM boletos WHERE conta_id = ? AND nosso_numero GLOB ''[0-9]*'' AND ' +
        'CAST(ltrim(nosso_numero, ''0'') AS INTEGER) >= ?', [JStr(Row, 'id'), Proximo]) > 0 then
        raise ApiError(400, 'validacao', Format('nosso_numero.proximo (%d) já foi usado nesta conta de cobrança; ' +
          'o próximo livre é %d. Omita o campo para não alterar.', [Proximo, JInt(Row, 'nosso_numero_proximo', 1)]));
    end;
    Db.Exec('UPDATE contas_cobranca SET nome = NULLIF(?, ''''), banco = ?, ambiente = ?, ativa = ?, data = ?, ' +
      'segredos = NULLIF(?, ''''), nosso_numero_proximo = CASE WHEN ? > 0 THEN ? ELSE nosso_numero_proximo END, ' +
      'updated_at = ? WHERE id = ?',
      [JStr(B, 'nome', JStr(Row, 'nome')), Banco, Amb, Ord(JBool(B, 'ativa', JInt(Row, 'ativa', 1) = 1)), Data, Sec,
       Proximo, Proximo, NowISO, JStr(Row, 'id')]);
    SendConta(Res, JStr(Row, 'id'));
  finally
    Row.Free;
  end;
end;

procedure HandleContaDelete(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetContaRow(Req.Param('id'), NormalizeDoc(Req.Param('cpf_cnpj')));
  try
    // com boletos, a conta só é desativada: o histórico continua consultável
    if Db.QueryInt('SELECT count(*) FROM boletos WHERE conta_id = ?', [JStr(Row, 'id')]) > 0 then
      Db.Exec('UPDATE contas_cobranca SET ativa = 0, segredos = NULL, updated_at = ? WHERE id = ?', [NowISO, JStr(Row, 'id')])
    else
      Db.Exec('DELETE FROM contas_cobranca WHERE id = ?', [JStr(Row, 'id')]);
    Res.NoContent;
  finally
    Row.Free;
  end;
end;

{ ---------- título (JSON <-> ACBr) ---------- }

function JDate(O: TJSONObject; const Name: string): TDateTime;
var
  S: string;
begin
  S := JStr(O, Name);
  if S = '' then Exit(0);
  Result := DateUtils.DateOf(ISOToDateTime(S, 0));
  if Result = 0 then
    raise ApiError(400, 'validacao', Format('%s: data inválida (%s); use AAAA-MM-DD.', [Name, S]));
end;

function DateISO(D: TDateTime): string;
begin
  if D = 0 then Result := '' else Result := FormatDateTime('yyyy-mm-dd', D);
end;

procedure SetLines(L: TStrings; O: TJSONObject; const Name: string);
var
  A: TJSONArray;
  I: Integer;
begin
  L.Clear;
  if (O = nil) or (O.IndexOfName(Name) < 0) then Exit;
  if O.Elements[Name] is TJSONArray then
  begin
    A := TJSONArray(O.Elements[Name]);
    for I := 0 to A.Count - 1 do
      L.Add(A.Items[I].AsString);
  end
  else if O.Elements[Name].JSONType = jtString then
    L.Text := O.Strings[Name];
end;

{ Preenche o título do ACBr com o JSON do boleto }

{ endereço do pagador/avalista: aceita campos no próprio objeto ou em "endereco" }
function EnderecoDe(P: TJSONObject): TJSONObject;
begin
  Result := JObj(P, 'endereco');
  if Result = nil then Result := P;
end;

procedure FillTitulo(B: TACBrBoleto; T: TACBrTitulo; O: TJSONObject);
var
  P, X: TJSONObject;
  Ds: TJSONArray;
  I: Integer;
  Instr: TJSONArray;
  TipoD: TACBrTipoDesconto;
  ValD: Double;
  DataD: TDateTime;
begin
  T.Vencimento := JDate(O, 'vencimento');
  T.DataDocumento := JDate(O, 'data_documento');
  if T.DataDocumento = 0 then T.DataDocumento := Date;
  T.DataProcessamento := Date;
  T.NumeroDocumento := JStr(O, 'numero_documento');
  T.SeuNumero := JStr(O, 'seu_numero');
  T.Carteira := JStr(O, 'carteira'); // antes do NossoNumero (validação do banco)
  T.NossoNumero := JStr(O, 'nosso_numero');
  T.ValorDocumento := JFloat(O, 'valor');
  T.EspecieDoc := JStr(O, 'especie_doc', 'DM');
  T.EspecieMod := JStr(O, 'especie_moeda', 'R$');
  if JBool(O, 'aceite', False) then T.Aceite := atSim else T.Aceite := atNao;
  T.LocalPagamento := JStr(O, 'local_pagamento', B.Banco.LocalPagamento);
  T.Parcela := JInt(O, 'parcela', 1);
  T.TotalParcelas := JInt(O, 'total_parcelas', 1);
  T.ValorAbatimento := JFloat(O, 'abatimento');
  T.DataLimitePagto := JDate(O, 'data_limite_pagamento');
  T.ValorOutrasDespesas := JFloat(O, 'outras_despesas');

  P := JObj(O, 'pagador');
  with T.Sacado do
  begin
    NomeSacado := JStr(P, 'nome');
    CNPJCPF := OnlyDigits(JStr(P, 'cpf_cnpj'));
    Pessoa := DFe.Boletos.Pessoa(CNPJCPF);
    Logradouro := JStr(EnderecoDe(P), 'logradouro');
    Numero := JStr(EnderecoDe(P), 'numero');
    Complemento := JStr(EnderecoDe(P), 'complemento');
    Bairro := JStr(EnderecoDe(P), 'bairro');
    Cidade := JStr(EnderecoDe(P), 'cidade');
    UF := UpperCase(JStr(EnderecoDe(P), 'uf'));
    CEP := OnlyDigits(JStr(EnderecoDe(P), 'cep'));
    Email := JStr(P, 'email');
    Fone := OnlyDigits(JStr(P, 'telefone'));
  end;
  X := JObj(O, 'avalista');
  if X <> nil then
    with T.Sacado.SacadoAvalista do
    begin
      NomeAvalista := JStr(X, 'nome');
      CNPJCPF := OnlyDigits(JStr(X, 'cpf_cnpj'));
      Pessoa := DFe.Boletos.Pessoa(CNPJCPF);
      Logradouro := JStr(EnderecoDe(X), 'logradouro');
      Numero := JStr(EnderecoDe(X), 'numero');
      Complemento := JStr(EnderecoDe(X), 'complemento');
      Bairro := JStr(EnderecoDe(X), 'bairro');
      Cidade := JStr(EnderecoDe(X), 'cidade');
      UF := UpperCase(JStr(EnderecoDe(X), 'uf'));
      CEP := OnlyDigits(JStr(EnderecoDe(X), 'cep'));
    end;

  // juros de mora
  X := JObj(O, 'juros');
  T.CodigoMoraJuros := cjIsento;
  if X <> nil then
  begin
    case JStr(X, 'tipo') of
      'valor_dia': T.CodigoMoraJuros := cjValorDia;
      'taxa_mensal': T.CodigoMoraJuros := cjTaxaMensal;
      'valor_mensal': T.CodigoMoraJuros := cjValorMensal;
      'taxa_diaria': T.CodigoMoraJuros := cjTaxaDiaria;
      '', 'isento': T.CodigoMoraJuros := cjIsento;
    else
      raise ApiError(400, 'validacao', 'juros.tipo: valor_dia, taxa_mensal, valor_mensal, taxa_diaria ou isento.');
    end;
    T.ValorMoraJuros := JFloat(X, 'valor');
    T.DataMoraJuros := JDate(X, 'data');
    if (T.DataMoraJuros = 0) and (T.CodigoMoraJuros <> cjIsento) then
      T.DataMoraJuros := IncDay(T.Vencimento, 1);
  end;

  // multa
  X := JObj(O, 'multa');
  T.CodigoMulta := cmIsento;
  if X <> nil then
  begin
    case JStr(X, 'tipo') of
      'percentual': begin T.CodigoMulta := cmPercentual; T.MultaValorFixo := False; end;
      'valor_fixo': begin T.CodigoMulta := cmValorFixo; T.MultaValorFixo := True; end;
      '', 'isento': T.CodigoMulta := cmIsento;
    else
      raise ApiError(400, 'validacao', 'multa.tipo: percentual, valor_fixo ou isento.');
    end;
    T.PercentualMulta := JFloat(X, 'valor');
    T.DataMulta := JDate(X, 'data');
    if (T.DataMulta = 0) and (T.CodigoMulta <> cmIsento) then
      T.DataMulta := IncDay(T.Vencimento, 1);
  end;

  // descontos (até 3)
  Ds := JArr(O, 'descontos');
  if Ds <> nil then
    for I := 0 to Min(Ds.Count, 3) - 1 do
    begin
      if not (Ds.Items[I] is TJSONObject) then Continue;
      X := TJSONObject(Ds.Items[I]);
      case JStr(X, 'tipo', 'valor_fixo') of
        'valor_fixo': TipoD := tdValorFixoAteDataInformada;
        'percentual': TipoD := tdPercentualAteDataInformada;
        'antecipacao_valor_dia_corrido': TipoD := tdValorAntecipacaoDiaCorrido;
        'antecipacao_valor_dia_util': TipoD := tdValorAntecipacaoDiaUtil;
        'antecipacao_percentual_dia_corrido': TipoD := tdPercentualSobreValorNominalDiaCorrido;
        'antecipacao_percentual_dia_util': TipoD := tdPercentualSobreValorNominalDiaUtil;
      else
        raise ApiError(400, 'validacao', 'descontos[].tipo inválido: ' + JStr(X, 'tipo'));
      end;
      ValD := JFloat(X, 'valor');
      DataD := JDate(X, 'data');
      if DataD = 0 then DataD := T.Vencimento;
      case I of
        0: begin T.TipoDesconto := TipoD; T.ValorDesconto := ValD; T.DataDesconto := DataD; end;
        1: begin T.TipoDesconto2 := TipoD; T.ValorDesconto2 := ValD; T.DataDesconto2 := DataD; end;
        2: begin T.TipoDesconto3 := TipoD; T.ValorDesconto3 := ValD; T.DataDesconto3 := DataD; end;
      end;
      if I = 0 then
        if TipoD in [tdPercentualAteDataInformada, tdPercentualSobreValorNominalDiaCorrido, tdPercentualSobreValorNominalDiaUtil] then
          T.CodigoDesconto := cdPercentual
        else
          T.CodigoDesconto := cdValorFixo;
    end;

  // protesto / negativação
  X := JObj(O, 'protesto');
  if (X <> nil) and (JInt(X, 'dias') > 0) then
  begin
    T.DiasDeProtesto := JInt(X, 'dias');
    if JStr(X, 'tipo_dias') = 'uteis' then
    begin
      T.TipoDiasProtesto := diUteis;
      T.CodigoNegativacao := cnProtestarUteis;
    end
    else
    begin
      T.TipoDiasProtesto := diCorridos;
      T.CodigoNegativacao := cnProtestarCorrido;
    end;
    T.DataProtesto := IncDay(T.Vencimento, T.DiasDeProtesto);
  end;
  X := JObj(O, 'negativacao');
  if (X <> nil) and (JInt(X, 'dias') > 0) then
  begin
    T.DiasDeNegativacao := JInt(X, 'dias');
    T.DataNegativacao := IncDay(T.Vencimento, T.DiasDeNegativacao);
    T.OrgaoNegativador := JStr(X, 'orgao');
    T.CodigoNegativacao := cnNegativar;
  end;

  SetLines(T.Mensagem, O, 'mensagem');
  SetLines(T.Informativo, O, 'informativo');
  Instr := JArr(O, 'instrucoes');
  if Instr <> nil then
    for I := 0 to Min(Instr.Count, 5) - 1 do
      case I of
        0: T.Instrucao1 := Instr.Items[I].AsString;
        1: T.Instrucao2 := Instr.Items[I].AsString;
        2: T.Instrucao3 := Instr.Items[I].AsString;
        3: T.Instrucao4 := Instr.Items[I].AsString;
        4: T.Instrucao5 := Instr.Items[I].AsString;
      end;
  if JStr(O, 'pix_emv') <> '' then
  begin
    T.QrCode.emv := JStr(O, 'pix_emv');
    T.QrCode.txId := JStr(O, 'pix_txid');
    T.QrCode.url := JStr(O, 'pix_url');
  end;
end;

{ Mescla B sobre A (objetos aninhados também); listas e escalares de B substituem }
procedure DeepMerge(A, B: TJSONObject);
var
  I: Integer;
  N: string;
begin
  for I := 0 to B.Count - 1 do
  begin
    N := B.Names[I];
    if (B.Items[I] is TJSONObject) and (A.IndexOfName(N) >= 0) and (A.Elements[N] is TJSONObject) then
      DeepMerge(TJSONObject(A.Elements[N]), TJSONObject(B.Items[I]))
    else
    begin
      if A.IndexOfName(N) >= 0 then A.Delete(N);
      A.Add(N, B.Items[I].Clone);
    end;
  end;
end;

procedure ValidarTitulo(O: TJSONObject);
var
  P: TJSONObject;
  E: EApiError;
begin
  E := ApiError(400, 'validacao', 'Boleto inválido.');
  if JStr(O, 'vencimento') = '' then E.AddDetail('titulo.vencimento é obrigatório.');
  if JFloat(O, 'valor') <= 0 then E.AddDetail('titulo.valor deve ser maior que zero.');
  P := JObj(O, 'pagador');
  if P = nil then
    E.AddDetail('titulo.pagador é obrigatório.')
  else
  begin
    if Trim(JStr(P, 'nome')) = '' then E.AddDetail('titulo.pagador.nome é obrigatório.');
    if not IsCpfCnpj(NormalizeDoc(JStr(P, 'cpf_cnpj'))) then E.AddDetail('titulo.pagador.cpf_cnpj inválido.');
    if Length(OnlyDigits(JStr(EnderecoDe(P), 'cep'))) <> 8 then E.AddDetail('titulo.pagador.cep inválido.');
    if Trim(JStr(EnderecoDe(P), 'uf')) = '' then E.AddDetail('titulo.pagador.uf é obrigatória.');
    if Trim(JStr(EnderecoDe(P), 'cidade')) = '' then E.AddDetail('titulo.pagador.cidade é obrigatória.');
  end;
  if (E.Details <> nil) and (E.Details.Count > 0) then raise E;
  E.Free;
end;

{ Código de barras e linha digitável calculados pelo ACBr (sem o banco) }
procedure CalcularCodigos(B: TACBrBoleto; T: TACBrTitulo; out CB, LD: string);
begin
  CB := '';
  LD := '';
  if T.NossoNumero = '' then Exit;
  try
    CB := B.Banco.MontarCodigoBarras(T);
    LD := B.Banco.MontarLinhaDigitavel(CB, T);
  except
    CB := '';
    LD := '';
  end;
end;

{ ---------- boletos: JSON de saída ---------- }

function GetBoletoRow(const Id: string): TJSONObject;
begin
  Result := Db.QueryOne('SELECT * FROM boletos WHERE id = ?', [Id]);
  if Result = nil then
    raise ApiError(404, 'boleto_nao_encontrado', 'Boleto não encontrado: ' + Id);
end;

procedure NullableFloat(O: TJSONObject; const Name: string; Row: TJSONObject);
var
  D: TJSONData;
begin
  D := Row.Find(Name);
  if (D = nil) or (D.JSONType = jtNull) then
    O.Add(Name, TJSONNull.Create)
  else
    O.Floats[Name] := D.AsFloat;
end;

function BoletoJSON(Row: TJSONObject): TJSONObject;
var
  Tit, Pix, Pag, P: TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['status'] := JStr(Row, 'status');
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  Result.Strings['cpf_cnpj'] := JStr(Row, 'cpf_cnpj');
  Result.Strings['conta_id'] := JStr(Row, 'conta_id');
  JSetNullableStr(Result, 'referencia', JStr(Row, 'referencia'));
  JSetNullableStr(Result, 'nosso_numero', JStr(Row, 'nosso_numero'));
  JSetNullableStr(Result, 'seu_numero', JStr(Row, 'seu_numero'));
  JSetNullableStr(Result, 'numero_documento', JStr(Row, 'numero_documento'));
  Result.Strings['vencimento'] := JStr(Row, 'vencimento');
  Result.Floats['valor'] := JFloat(Row, 'valor');
  JSetNullableStr(Result, 'linha_digitavel', JStr(Row, 'linha_digitavel'));
  JSetNullableStr(Result, 'codigo_barras', JStr(Row, 'codigo_barras'));
  JSetNullableStr(Result, 'url', JStr(Row, 'url'));
  if JStr(Row, 'pix_emv') <> '' then
  begin
    Pix := TJSONObject.Create;
    Pix.Strings['emv'] := JStr(Row, 'pix_emv');
    JSetNullableStr(Pix, 'txid', JStr(Row, 'pix_txid'));
    JSetNullableStr(Pix, 'url', JStr(Row, 'pix_url'));
    Result.Add('pix', Pix);
  end
  else
    Result.Add('pix', TJSONNull.Create);
  JSetNullableStr(Result, 'situacao_banco', JStr(Row, 'situacao_banco'));
  NullableFloat(Result, 'valor_pago', Row);
  JSetNullableStr(Result, 'data_pagamento', JStr(Row, 'data_pagamento'));
  JSetNullableStr(Result, 'data_baixa', JStr(Row, 'data_baixa'));
  Tit := ParseJSONObject(JStr(Row, 'titulo', '{}'));
  try
    P := JObj(Tit, 'pagador');
    Pag := TJSONObject.Create;
    Pag.Strings['nome'] := JStr(P, 'nome');
    Pag.Strings['cpf_cnpj'] := JStr(P, 'cpf_cnpj');
    JSetNullableStr(Pag, 'email', JStr(P, 'email'));
    Result.Add('pagador', Pag);
  finally
    Tit.Free;
  end;
  if JStr(Row, 'mensagens') <> '' then
    Result.Add('mensagens', GetJSON(JStr(Row, 'mensagens')))
  else
    Result.Add('mensagens', TJSONArray.Create);
  Result.Strings['updated_at'] := JStr(Row, 'updated_at');
end;

procedure SendBoleto(Res: THttpResponse; const Id: string; Status: Integer = 200);
var
  Row: TJSONObject;
begin
  Row := GetBoletoRow(Id);
  try
    Res.SendJSON(BoletoJSON(Row), Status);
  finally
    Row.Free;
  end;
end;

function ComandoJSON(Row: TJSONObject; WithBoleto: Boolean): TJSONObject;
var
  B: TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['tipo'] := JStr(Row, 'tipo');
  JSetNullableStr(Result, 'comando', JStr(Row, 'comando'));
  Result.Strings['status'] := JStr(Row, 'status');
  JSetNullableStr(Result, 'boleto_id', JStr(Row, 'boleto_id'));
  Result.Strings['conta_id'] := JStr(Row, 'conta_id');
  if JStr(Row, 'mensagens') <> '' then
    Result.Add('mensagens', GetJSON(JStr(Row, 'mensagens')))
  else
    Result.Add('mensagens', TJSONArray.Create);
  if JStr(Row, 'resposta') <> '' then
    Result.Add('resposta', GetJSON(JStr(Row, 'resposta')))
  else
    Result.Add('resposta', TJSONNull.Create);
  Result.Strings['updated_at'] := JStr(Row, 'updated_at');
  if WithBoleto and (JStr(Row, 'boleto_id') <> '') then
  begin
    B := Db.QueryOne('SELECT * FROM boletos WHERE id = ?', [JStr(Row, 'boleto_id')]);
    if B <> nil then
      try
        Result.Add('boleto', BoletoJSON(B));
      finally
        B.Free;
      end;
  end;
end;

{ ---------- retorno do banco ---------- }

function Mensagem(const Codigo, Descricao, Campo: string): TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['codigo'] := FixText(Codigo);
  Result.Strings['descricao'] := FixText(Descricao);
  JSetNullableStr(Result, 'campo', FixText(Campo));
end;

function MensagensRetorno(R: TACBrBoletoRetornoWS): TJSONArray;
var
  I: Integer;
begin
  Result := TJSONArray.Create;
  for I := 0 to R.ListaRejeicao.Count - 1 do
    Result.Add(Mensagem(R.ListaRejeicao[I].Codigo, R.ListaRejeicao[I].Mensagem, R.ListaRejeicao[I].Campo));
  if (Result.Count = 0) and not ((R.HTTPResultCode >= 200) and (R.HTTPResultCode < 300)) then
    Result.Add(Mensagem(IntToStr(R.HTTPResultCode),
      IfThen(Trim(R.MsgRetorno) <> '', R.MsgRetorno, 'O banco respondeu HTTP ' + IntToStr(R.HTTPResultCode)), ''));
end;

function RespOk(R: TACBrBoletoRetornoWS): Boolean;
begin
  Result := (R.HTTPResultCode >= 200) and (R.HTTPResultCode < 300) and (R.ListaRejeicao.Count = 0);
end;

{ Sem resposta útil do banco: vale tentar de novo }
function RespTransitoria(R: TACBrBoletoRetornoWS): Boolean;
begin
  Result := (R.HTTPResultCode = 0) or (R.HTTPResultCode = 408) or (R.HTTPResultCode = 429) or
    (R.HTTPResultCode >= 500);
end;

function FirstOf(const A, B: string; const C: string = ''): string;
begin
  if Trim(A) <> '' then Result := Trim(A)
  else if Trim(B) <> '' then Result := Trim(B)
  else Result := Trim(C);
end;

{ Situação do banco -> status do boleto. Cada banco escreve a sua; vale o que se reconhece }
function StatusDaSituacao(const Situacao: string; ValorPago: Double; const Atual: string): string;
var
  S: string;
begin
  S := UpperCase(Situacao);
  // "UNPAID", "NAO PAGO", "A PAGAR", "AGUARDANDO PAGAMENTO" não são pagamento
  if (Pos('UNPAID', S) > 0) or (Pos('NAO PAG', S) > 0) or (Pos('NÃO PAG', S) > 0) or (Pos('A PAGAR', S) > 0) or
    (Pos('AGUARDANDO PAG', S) > 0) then
    S := '';
  if (ValorPago > 0) or (Pos('LIQUID', S) > 0) or (Pos('PAGO', S) > 0) or (Pos('PAID', S) > 0) or
    (Pos('RECEIVED', S) > 0) or (Pos('CONFIRMED', S) > 0) or (Pos('CREDITADO', S) > 0) or (Pos('RECEBIDO', S) > 0) then
    Result := 'liquidado'
  else if (Pos('BAIX', S) > 0) or (Pos('CANCEL', S) > 0) or (Pos('EXPIRED', S) > 0) or
    (Pos('REFUNDED', S) > 0) or (Pos('DELETED', S) > 0) or (Pos('PERDAS', S) > 0) then
    Result := 'baixado'
  else if (Atual = 'liquidado') or (Atual = 'baixado') then
    Result := Atual
  else
    Result := 'registrado';
end;

{ Grava no boleto o que o banco devolveu (registro ou consulta) }

{ "00190000090312855700000000100172716970000015050" -> "00190.00009 03128.557000 00000.100172 7 16970000015050" }
function FormatarLinhaDigitavel(const L: string): string;
var
  D: string;
begin
  D := OnlyDigits(L);
  if Length(D) <> 47 then Exit(Trim(L));
  Result := Copy(D, 1, 5) + '.' + Copy(D, 6, 5) + ' ' + Copy(D, 11, 5) + '.' + Copy(D, 16, 6) + ' ' +
    Copy(D, 22, 5) + '.' + Copy(D, 27, 6) + ' ' + Copy(D, 33, 1) + ' ' + Copy(D, 34, 14);
end;

procedure AplicarRetorno(const BoletoId: string; R: TACBrBoletoRetornoWS; B: TACBrBoleto; T: TACBrTitulo;
  const StatusAtual: string; AtualizarStatus: Boolean);
var
  TR: TACBrBoletoTituloRet;
  Nosso, LD, CB, LD2, CB2, Situacao, Status, DataPag, DataBaixa: string;
begin
  TR := R.DadosRet.TituloRet;
  // o nosso número local (formato do ACBr) prevalece; o do banco só quando o banco é quem gera
  Nosso := FirstOf(T.NossoNumero, R.DadosRet.IDBoleto.NossoNum, TR.NossoNumero);
  LD := FormatarLinhaDigitavel(FirstOf(R.DadosRet.IDBoleto.LinhaDig, TR.LinhaDig));
  CB := FirstOf(R.DadosRet.IDBoleto.CodBarras, TR.CodBarras);
  if (LD = '') or (CB = '') then
  begin
    if Nosso <> T.NossoNumero then T.NossoNumero := Nosso;
    CalcularCodigos(B, T, CB2, LD2);
    if LD = '' then LD := LD2;
    if CB = '' then CB := CB2;
  end;
  Situacao := FixText(TR.EstadoTituloCobranca);
  if (Situacao = '') and (TR.CodigoEstadoTituloCobranca <> '') then
    Situacao := TR.CodigoEstadoTituloCobranca;
  Status := StatusAtual;
  if AtualizarStatus then
    Status := StatusDaSituacao(Situacao, TR.ValorPago, StatusAtual);
  DataPag := '';
  if Status = 'liquidado' then
    DataPag := DateISO(IfThen(TR.DataCredito > 0, TR.DataCredito, IfThen(TR.DataMovimento > 0, TR.DataMovimento, TR.DataBaixa)));
  DataBaixa := DateISO(TR.DataBaixa);
  Db.Exec('UPDATE boletos SET status = ?, nosso_numero = coalesce(NULLIF(nosso_numero, ''''), NULLIF(?, '''')), ' +
    'linha_digitavel = coalesce(NULLIF(?, ''''), linha_digitavel), codigo_barras = coalesce(NULLIF(?, ''''), codigo_barras), ' +
    'url = coalesce(NULLIF(?, ''''), url), pix_emv = coalesce(NULLIF(?, ''''), pix_emv), ' +
    'pix_txid = coalesce(NULLIF(?, ''''), pix_txid), pix_url = coalesce(NULLIF(?, ''''), pix_url), ' +
    'situacao_banco = coalesce(NULLIF(?, ''''), situacao_banco), ' +
    'valor_pago = CASE WHEN ? > 0 THEN ? ELSE valor_pago END, ' +
    'data_pagamento = coalesce(NULLIF(?, ''''), data_pagamento), data_baixa = coalesce(NULLIF(?, ''''), data_baixa), ' +
    'mensagens = ''[]'', updated_at = ? WHERE id = ?',
    [Status, Nosso, LD, CB, FirstOf(R.DadosRet.IDBoleto.URLPDF, R.DadosRet.IDBoleto.URL, TR.URL),
     TR.EMV, TR.TxId, TR.UrlPix, Situacao, TR.ValorPago, TR.ValorPago, DataPag, DataBaixa, NowISO, BoletoId]);
end;

{ ---------- comandos ---------- }

procedure FinishComando(const Id, Status: string; Msgs: TJSONArray; const Resposta: string);
begin
  try
    Db.Exec('UPDATE boleto_comandos SET status = ?, mensagens = ?, resposta = NULLIF(?, ''''), updated_at = ? WHERE id = ?',
      [Status, Msgs.AsJSON, Resposta, NowISO, Id]);
  finally
    Msgs.Free;
  end;
end;

function NovoComando(const BoletoId, ContaId, Tipo, Comando, Dados: string): string;
begin
  Result := NewId('cmd');
  Db.Exec('INSERT INTO boleto_comandos (id, boleto_id, conta_id, tipo, comando, dados, status, created_at, updated_at) ' +
    'VALUES (?, NULLIF(?, ''''), ?, ?, NULLIF(?, ''''), NULLIF(?, ''''), ''pendente'', ?, ?)',
    [Result, BoletoId, ContaId, Tipo, Comando, Dados, NowISO, NowISO]);
end;

function OcorrenciaDoComando(const C: string): TACBrTipoOcorrencia;
var
  V: Integer;
begin
  case C of
    'vencimento': Result := toRemessaAlterarVencimento;
    'valor': Result := toRemessaAlteracaoValorNominal;
    'conceder_desconto': Result := toRemessaConcederDesconto;
    'alterar_desconto': Result := toRemessaAlterarDesconto;
    'cancelar_desconto': Result := toRemessaCancelarDesconto;
    'conceder_abatimento': Result := toRemessaConcederAbatimento;
    'alterar_abatimento': Result := toRemessaAlterarValorAbatimento;
    'cancelar_abatimento': Result := toRemessaCancelarAbatimento;
    'alterar_juros': Result := toRemessaAlterarJurosMora;
    'dispensar_juros': Result := toRemessaDispensarJuros;
    'alterar_multa': Result := toRemessaAlterarMulta;
    'dispensar_multa': Result := toRemessaDispensarMulta;
    'protestar': Result := toRemessaProtestar;
    'sustar_protesto': Result := toRemessaSustarProtesto;
    'cancelar_protesto': Result := toRemessaCancelarInstrucaoProtesto;
    'seu_numero': Result := toRemessaAlterarSeuNumero;
    'pagador': Result := toRemessaAlterarNomeEnderecoSacado;
    'prazo_limite': Result := toRemessaAlterarPrazoLimiteRecebimento;
  else
    // nome do enumerado do ACBr, para o que não tem apelido (ex.: toRemessaAlterarValorTitulo)
    V := GetEnumValue(TypeInfo(TACBrTipoOcorrencia), C);
    if (V < 0) or not AnsiStartsStr('toRemessa', C) then
      raise ApiError(400, 'validacao', 'comando desconhecido: ' + C);
    Result := TACBrTipoOcorrencia(V);
  end;
end;

{ Monta o ACBrBoleto com as credenciais e o título do boleto }
function BoletoComTitulo(Conta, Row: TJSONObject; Tit: TJSONObject; out T: TACBrTitulo; out Hook: TTokenHook): TACBrBoleto;
begin
  Result := NewBoleto(Conta, True, Hook);
  try
    T := Result.CriarTituloNaLista;
    FillTitulo(Result, T, Tit);
    if JStr(Row, 'nosso_numero') <> '' then
      T.NossoNumero := JStr(Row, 'nosso_numero');
  except
    Result.Free;
    FreeAndNil(Hook);
    raise;
  end;
end;

procedure Enviar(B: TACBrBoleto; Op: TOperacao);
var
  I: Integer;
begin
  // o ACBr acumula o retorno no título; um envio anterior (ex.: consulta 404) não pode contaminar o próximo
  for I := 0 to B.ListadeBoletos.Count - 1 do
    with B.ListadeBoletos[I].RetornoWeb do
    begin
      ListaRejeicao.Clear;
      HTTPResultCode := 0;
      MsgRetorno := '';
      CodRetorno := '';
      JSON := '';
    end;
  B.ListaConsultaRetornoWeb.Clear;
  B.Configuracoes.WebService.Operacao := Op;
  B.Enviar;
end;

function Retorno(B: TACBrBoleto): TACBrBoletoRetornoWS;
begin
  if B.TotalListaRetornoWeb = 0 then
    raise EJobRetry.Create('o banco não devolveu resposta', 0);
  Result := B.ListaRetornoWeb[0];
end;

{ Erro HTTP do banco: 401 (token vencido) e falhas transitórias voltam para a fila }
procedure TratarFalha(R: TACBrBoletoRetornoWS; const Conta: TJSONObject; Attempt: Integer);
begin
  if Attempt >= MaxAttempts then Exit;
  if R.HTTPResultCode = 401 then
  begin
    ForgetToken(TokenKey(Conta));
    raise EJobRetry.Create('banco recusou o token (HTTP 401); pedindo outro', 2);
  end;
  if RespTransitoria(R) then
    raise EJobRetry.Create(Format('banco indisponível (HTTP %d) %s', [R.HTTPResultCode, Copy(R.MsgRetorno, 1, 300)]), 0);
end;

procedure ExecRegistro(Cmd, Conta, Row: TJSONObject; Attempt: Integer);
var
  B: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  Tit: TJSONObject;
  R: TACBrBoletoRetornoWS;
  M: TJSONArray;
begin
  if JStr(Row, 'status') <> 'pendente' then
  begin
    FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, '');
    Exit;
  end;
  Tit := ParseJSONObject(JStr(Row, 'titulo'));
  B := BoletoComTitulo(Conta, Row, Tit, T, Hook);
  try
    // nova tentativa: se o primeiro envio chegou ao banco, o boleto já existe
    if ((Attempt > 1) or (Pos('"reenvio"', JStr(Cmd, 'dados')) > 0)) and (T.NossoNumero <> '') then
    begin
      try
        Enviar(B, tpConsultaDetalhe);
        if (B.TotalListaRetornoWeb > 0) and RespOk(B.ListaRetornoWeb[0]) then
        begin
          AplicarRetorno(JStr(Row, 'id'), B.ListaRetornoWeb[0], B, T, 'registrado', True);
          FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, B.ListaRetornoWeb[0].JSON);
          Exit;
        end;
      except
        on E: Exception do
          LogInfo('consulta antes de reenviar falhou', ['boleto', JStr(Row, 'id'), 'error', E.Message]);
      end;
    end;
    Enviar(B, tpInclui);
    R := Retorno(B);
    if RespOk(R) then
    begin
      AplicarRetorno(JStr(Row, 'id'), R, B, T, 'registrado', False);
      FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, R.JSON);
      LogInfo('boleto registrado', ['id', JStr(Row, 'id'), 'banco', JStr(Conta, 'banco')]);
    end
    else
    begin
      TratarFalha(R, Conta, Attempt);
      M := MensagensRetorno(R);
      Db.Exec('UPDATE boletos SET status = ?, mensagens = ?, updated_at = ? WHERE id = ?',
        [IfThen(RespTransitoria(R), 'erro', 'rejeitado'), M.AsJSON, NowISO, JStr(Row, 'id')]);
      FinishComando(JStr(Cmd, 'id'), IfThen(RespTransitoria(R), 'erro', 'rejeitado'), M, R.JSON);
      LogInfo('boleto rejeitado', ['id', JStr(Row, 'id'), 'http', R.HTTPResultCode]);
    end;
  finally
    B.Free;
    Hook.Free;
    Tit.Free;
  end;
end;

procedure ExecConsulta(Cmd, Conta, Row: TJSONObject; Attempt: Integer);
var
  B: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  Tit: TJSONObject;
  R: TACBrBoletoRetornoWS;
begin
  Tit := ParseJSONObject(JStr(Row, 'titulo'));
  B := BoletoComTitulo(Conta, Row, Tit, T, Hook);
  try
    if T.NossoNumero = '' then
      raise ApiError(400, 'sem_nosso_numero', 'O boleto ainda não tem nosso número para consultar no banco.');
    Enviar(B, tpConsultaDetalhe);
    R := Retorno(B);
    if RespOk(R) then
    begin
      AplicarRetorno(JStr(Row, 'id'), R, B, T, JStr(Row, 'status'), True);
      FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, R.JSON);
    end
    else
    begin
      TratarFalha(R, Conta, Attempt);
      FinishComando(JStr(Cmd, 'id'), 'rejeitado', MensagensRetorno(R), R.JSON);
    end;
  finally
    B.Free;
    Hook.Free;
    Tit.Free;
  end;
end;

procedure ExecBaixa(Cmd, Conta, Row: TJSONObject; Attempt: Integer);
var
  B: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  Tit: TJSONObject;
  R: TACBrBoletoRetornoWS;
begin
  Tit := ParseJSONObject(JStr(Row, 'titulo'));
  B := BoletoComTitulo(Conta, Row, Tit, T, Hook);
  try
    T.OcorrenciaOriginal.Tipo := toRemessaBaixar;
    Enviar(B, tpBaixa);
    R := Retorno(B);
    if RespOk(R) then
    begin
      Db.Exec('UPDATE boletos SET status = ''baixado'', data_baixa = ?, updated_at = ? WHERE id = ?',
        [DateISO(Date), NowISO, JStr(Row, 'id')]);
      FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, R.JSON);
      LogInfo('boleto baixado', ['id', JStr(Row, 'id')]);
    end
    else
    begin
      TratarFalha(R, Conta, Attempt);
      FinishComando(JStr(Cmd, 'id'), 'rejeitado', MensagensRetorno(R), R.JSON);
    end;
  finally
    B.Free;
    Hook.Free;
    Tit.Free;
  end;
end;

procedure ExecAlteracao(Cmd, Conta, Row: TJSONObject; Attempt: Integer);
var
  B: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  Tit, Dados, Novo: TJSONObject;
  R: TACBrBoletoRetornoWS;
  CB, LD: string;
begin
  Dados := ParseJSONObject(JStr(Cmd, 'dados', '{}'));
  Tit := ParseJSONObject(JStr(Row, 'titulo'));
  B := nil;
  Hook := nil;
  try
    Novo := JObj(Dados, 'titulo');
    if Novo <> nil then
      DeepMerge(Tit, Novo);
    B := BoletoComTitulo(Conta, Row, Tit, T, Hook);
    T.OcorrenciaOriginal.Tipo := OcorrenciaDoComando(JStr(Cmd, 'comando'));
    Enviar(B, tpAltera);
    R := Retorno(B);
    if RespOk(R) then
    begin
      // vencimento e valor entram no código de barras
      CalcularCodigos(B, T, CB, LD);
      Db.Exec('UPDATE boletos SET titulo = ?, vencimento = ?, valor = ?, seu_numero = NULLIF(?, ''''), ' +
        'pagador_email = NULLIF(?, ''''), linha_digitavel = coalesce(NULLIF(?, ''''), linha_digitavel), ' +
        'codigo_barras = coalesce(NULLIF(?, ''''), codigo_barras), updated_at = ? WHERE id = ?',
        [Tit.AsJSON, JStr(Tit, 'vencimento'), JFloat(Tit, 'valor'), JStr(Tit, 'seu_numero'),
         JStr(JObj(Tit, 'pagador'), 'email'), LD, CB, NowISO, JStr(Row, 'id')]);
      FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, R.JSON);
      LogInfo('boleto alterado', ['id', JStr(Row, 'id'), 'comando', JStr(Cmd, 'comando')]);
    end
    else
    begin
      TratarFalha(R, Conta, Attempt);
      FinishComando(JStr(Cmd, 'id'), 'rejeitado', MensagensRetorno(R), R.JSON);
    end;
  finally
    B.Free;
    Hook.Free;
    Tit.Free;
    Dados.Free;
  end;
end;

function SemZeros(const S: string): string;
var
  I: Integer;
begin
  Result := OnlyDigits(S);
  I := 1;
  while (I < Length(Result)) and (Result[I] = '0') do Inc(I);
  Result := Copy(Result, I, MaxInt);
end;

{ Consulta em lote no banco (tpConsulta) e atualiza os boletos locais encontrados }
procedure ExecSincronizacao(Cmd, Conta: TJSONObject; Attempt: Integer);
const
  MaxPaginas = 50;
var
  B, Tmp: TACBrBoleto;
  Hook: TTokenHook;
  Dados, Item, Resp, Loc, LocTit: TJSONObject;
  Hook2: TTokenHook;
  Itens: TJSONArray;
  R: TACBrBoletoRetornoWS;
  TR: TACBrBoletoTituloRet;
  I, Pag, Atualizados: Integer;
  De, Ate: TDateTime;
  Situacao, Status, Nosso, LocId: string;
  Continua: Boolean;
  T: TACBrTitulo;
begin
  Dados := ParseJSONObject(JStr(Cmd, 'dados', '{}'));
  B := NewBoleto(Conta, True, Hook);
  Itens := TJSONArray.Create;
  Atualizados := 0;
  try
    De := JDate(Dados, 'de');
    Ate := JDate(Dados, 'ate');
    if De = 0 then De := IncDay(Date, -30);
    if Ate = 0 then Ate := Date;
    with B.Configuracoes.WebService.Filtro do
    begin
      case JStr(Dados, 'situacao', 'baixados') of
        'abertos': indicadorSituacao := isbAberto;
        'cancelados': indicadorSituacao := isbCancelado;
      else
        indicadorSituacao := isbBaixado;
      end;
      case JStr(Dados, 'data', 'movimento') of
        'vencimento': begin dataVencimento.DataInicio := De; dataVencimento.DataFinal := Ate; end;
        'registro': begin dataRegistro.DataInicio := De; dataRegistro.DataFinal := Ate; end;
      else
        begin dataMovimento.DataInicio := De; dataMovimento.DataFinal := Ate; end;
      end;
    end;
    Pag := 0;
    repeat
      Inc(Pag);
      Enviar(B, tpConsulta);
      Continua := False;
      for I := 0 to B.ListaConsultaRetornoWeb.Count - 1 do
      begin
        R := B.ListaConsultaRetornoWeb[I];
        // o ACBr só preenche o código HTTP na primeira entrada da página
        if (I > 0) and (R.HTTPResultCode = 0) then
          R.HTTPResultCode := B.ListaConsultaRetornoWeb[0].HTTPResultCode;
        if not RespOk(R) then
        begin
          TratarFalha(R, Conta, Attempt);
          if R.ListaRejeicao.Count > 0 then
          begin
            FinishComando(JStr(Cmd, 'id'), 'rejeitado', MensagensRetorno(R), R.JSON);
            Exit;
          end;
          Continue;
        end;
        TR := R.DadosRet.TituloRet;
        Nosso := FirstOf(TR.NossoNumero, R.DadosRet.IDBoleto.NossoNum);
        if (Nosso = '') and (TR.SeuNumero = '') then Continue;
        Situacao := FixText(TR.EstadoTituloCobranca);
        Item := TJSONObject.Create;
        Item.Strings['nosso_numero'] := Nosso;
        JSetNullableStr(Item, 'seu_numero', TR.SeuNumero);
        JSetNullableStr(Item, 'situacao_banco', Situacao);
        Item.Strings['vencimento'] := DateISO(TR.Vencimento);
        Item.Floats['valor'] := TR.ValorDocumento;
        Item.Floats['valor_pago'] := TR.ValorPago;
        // boleto local: pelo nosso número (sem zeros à esquerda) ou pelo seu número
        Loc := Db.QueryOne('SELECT id, status, titulo, nosso_numero FROM boletos WHERE conta_id = ? AND ' +
          '((ltrim(nosso_numero, ''0'') IN (?, ?) AND ? <> '''') OR (seu_numero = ? AND ? <> '''')) LIMIT 1',
          [JStr(Conta, 'id'), SemZeros(Nosso), SemZeros(FirstOf(TR.NossoNumeroCorrespondente, Nosso)), SemZeros(Nosso),
           TR.SeuNumero, TR.SeuNumero]);
        LocId := '';
        if Loc <> nil then
          try
            LocId := JStr(Loc, 'id');
            Status := StatusDaSituacao(Situacao, TR.ValorPago, JStr(Loc, 'status'));
            Tmp := NewBoleto(Conta, False, Hook2);
            LocTit := ParseJSONObject(JStr(Loc, 'titulo'));
            try
              T := Tmp.CriarTituloNaLista;
              FillTitulo(Tmp, T, LocTit);
              T.NossoNumero := JStr(Loc, 'nosso_numero');
              AplicarRetorno(LocId, R, Tmp, T, Status, True);
            finally
              LocTit.Free;
              Tmp.Free;
            end;
            Inc(Atualizados);
          finally
            Loc.Free;
          end;
        JSetNullableStr(Item, 'boleto_id', LocId);
        Itens.Add(Item);
        if R.indicadorContinuidade then Continua := True;
      end;
      if Continua and (B.ListaConsultaRetornoWeb.Count > 0) then
        B.Configuracoes.WebService.Filtro.indiceContinuidade :=
          B.ListaConsultaRetornoWeb[B.ListaConsultaRetornoWeb.Count - 1].proximoIndice;
    until (not Continua) or (Pag >= MaxPaginas);
    Resp := TJSONObject.Create;
    try
      Resp.Integers['consultados'] := Itens.Count;
      Resp.Integers['atualizados'] := Atualizados;
      Resp.Add('itens', Itens);
      Itens := nil;
      FinishComando(JStr(Cmd, 'id'), 'concluido', TJSONArray.Create, Resp.AsJSON);
    finally
      Resp.Free;
    end;
    LogInfo('sincronização de boletos', ['conta', JStr(Conta, 'id'), 'atualizados', Atualizados]);
  finally
    Itens.Free;
    B.Free;
    Hook.Free;
    Dados.Free;
  end;
end;


{ código HTTP de uma falha de autenticação do ACBrBoleto ("Falha na Autenticação: HTTP_Code=401 ...") }
function AuthHttpCode(const Msg: string): Integer;
var
  P, I: Integer;
begin
  Result := 0;
  if Pos('Autentica', Msg) = 0 then Exit;
  P := Pos('HTTP_Code=', Msg);
  if P = 0 then Exit;
  I := P + Length('HTTP_Code=');
  while (I <= Length(Msg)) and (Msg[I] in ['0'..'9']) do Inc(I);
  Result := StrToIntDef(Copy(Msg, P + Length('HTTP_Code='), I - P - Length('HTTP_Code=')), 0);
end;

procedure JobComando(Job: TJSONObject);
var
  Cmd, Conta, Row: TJSONObject;
  Msgs: TJSONArray;
  AuthCode: Integer;
  Attempt: Integer;
  Tipo: string;
begin
  Attempt := JInt(Job, 'attempts', 1);
  Cmd := Db.QueryOne('SELECT * FROM boleto_comandos WHERE id = ?', [JStr(Job, 'target_id')]);
  if Cmd = nil then Exit;
  Conta := nil;
  Row := nil;
  try
    if JStr(Cmd, 'status') <> 'pendente' then Exit;
    Tipo := JStr(Cmd, 'tipo');
    try
      Conta := GetContaRow(JStr(Cmd, 'conta_id'));
      if JStr(Cmd, 'boleto_id') <> '' then
        Row := GetBoletoRow(JStr(Cmd, 'boleto_id'));
      case Tipo of
        'registro': ExecRegistro(Cmd, Conta, Row, Attempt);
        'consulta': ExecConsulta(Cmd, Conta, Row, Attempt);
        'baixa': ExecBaixa(Cmd, Conta, Row, Attempt);
        'alteracao': ExecAlteracao(Cmd, Conta, Row, Attempt);
        'sincronizacao': ExecSincronizacao(Cmd, Conta, Attempt);
      end;
    except
      on E: EJobRetry do
        raise;
      on E: Exception do
      begin
        // credenciais recusadas pelo banco: não adianta repetir
        AuthCode := AuthHttpCode(E.Message);
        if (AuthCode >= 400) and (AuthCode < 500) and (AuthCode <> 408) and (AuthCode <> 429) then
        begin
          Msgs := TJSONArray.Create;
          Msgs.Add(Mensagem('autenticacao', Format('O banco recusou as credenciais da conta de cobrança (HTTP %d). ' +
            'Confira client_id, client_secret, key_user, scope e certificado. %s', [AuthCode, FixText(E.Message)]), ''));
        end
        // falha de comunicação (token, TLS, DNS): tenta de novo; o resto é erro do pedido
        else if (Attempt < MaxAttempts) and not (E is EApiError) then
          raise EJobRetry.Create(FixText(E.Message), 0)
        else
        begin
          Msgs := TJSONArray.Create;
          Msgs.Add(Mensagem(IfThen(E is EApiError, EApiError(E).Code, 'erro'), FixText(E.Message), ''));
        end;
        if (Tipo = 'registro') and (Row <> nil) then
          Db.Exec('UPDATE boletos SET status = ''erro'', mensagens = ?, updated_at = ? WHERE id = ? AND status = ''pendente''',
            [Msgs.AsJSON, NowISO, JStr(Row, 'id')]);
        FinishComando(JStr(Cmd, 'id'), 'erro', Msgs, '');
        LogWarn('comando de boleto com erro', ['comando', JStr(Cmd, 'id'), 'tipo', Tipo, 'error', E.Message]);
      end;
    end;
  finally
    Row.Free;
    Conta.Free;
    Cmd.Free;
  end;
end;

{ ---------- handlers de boletos ---------- }

function ReservarNossoNumero(const ContaId: string): string;
var
  N: Int64;
begin
  Db.BeginTx;
  try
    N := Db.QueryInt('SELECT nosso_numero_proximo FROM contas_cobranca WHERE id = ?', [ContaId], 1);
    // pula números já usados (ex.: informados à mão no boleto)
    while Db.QueryInt('SELECT count(*) FROM boletos WHERE conta_id = ? AND ltrim(nosso_numero, ''0'') = ?',
      [ContaId, IntToStr(N)]) > 0 do
      Inc(N);
    Db.Exec('UPDATE contas_cobranca SET nosso_numero_proximo = ? WHERE id = ?', [N + 1, ContaId]);
    Db.Commit;
  except
    Db.Rollback;
    raise;
  end;
  Result := IntToStr(N);
end;

{ Título final: padrão da conta (titulo_padrao) + pedido }
function MontarTitulo(Conta, Pedido: TJSONObject): TJSONObject;
var
  Data, Padrao: TJSONObject;
begin
  Data := ParseJSONObject(JStr(Conta, 'data', '{}'));
  try
    Padrao := JObj(Data, 'titulo_padrao');
    if Padrao <> nil then
      Result := TJSONObject(Padrao.Clone)
    else
      Result := TJSONObject.Create;
    DeepMerge(Result, Pedido);
    if (JStr(Result, 'carteira') = '') and (JStr(Data, 'carteira') <> '') then
      Result.Strings['carteira'] := JStr(Data, 'carteira');
  finally
    Data.Free;
  end;
end;

function ContaDoPedido(B: TJSONObject): TJSONObject;
begin
  if JStr(B, 'conta_id') = '' then
    raise ApiError(400, 'validacao', 'Informe conta_id (a conta de cobrança).');
  Result := GetContaRow(JStr(B, 'conta_id'));
  if JInt(Result, 'ativa', 1) <> 1 then
  begin
    Result.Free;
    raise ApiError(400, 'conta_inativa', 'A conta de cobrança está desativada.');
  end;
end;

procedure HandleCriar(Req: THttpRequest; Res: THttpResponse);
var
  B, Conta, Tit, Data: TJSONObject;
  Id, Ref, Existing, Doc, CmdId, CB, LD: string;
  Info: TBancoInfo;
  Bol: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  JobId: Int64;
begin
  B := Req.JSON;
  if (B = nil) or (JObj(B, 'titulo') = nil) then
    raise ApiError(400, 'validacao', 'Informe conta_id e titulo.');
  Conta := ContaDoPedido(B);
  Tit := nil;
  Data := nil;
  try
    Doc := JStr(Conta, 'cpf_cnpj');
    Ref := Trim(JStr(B, 'referencia'));
    if Ref <> '' then
    begin
      Existing := Db.QueryValue('SELECT id FROM boletos WHERE cpf_cnpj = ? AND referencia = ?', [Doc, Ref], '');
      if Existing <> '' then
      begin
        SendBoleto(Res, Existing);
        Exit;
      end;
    end;
    Info := BancoOf(Conta);
    Tit := MontarTitulo(Conta, JObj(B, 'titulo'));
    ValidarTitulo(Tit);
    // confere o título no ACBr antes de gastar um nosso número
    Bol := NewBoleto(Conta, False, Hook);
    try
      T := Bol.CriarTituloNaLista;
      try
        FillTitulo(Bol, T, Tit);
      except
        on E: EApiError do raise;
        on E: Exception do raise ApiError(400, 'validacao', 'Título inválido: ' + FixText(E.Message));
      end;
    finally
      Bol.Free;
    end;
    Data := ParseJSONObject(JStr(Conta, 'data', '{}'));
    if (JStr(Tit, 'nosso_numero') = '') and not Info.NossoNumeroBanco and
      JBool(JObj(Data, 'nosso_numero'), 'automatico', True) then
      Tit.Strings['nosso_numero'] := ReservarNossoNumero(JStr(Conta, 'id'))
    else if (JStr(Tit, 'nosso_numero') <> '') and (Db.QueryInt('SELECT count(*) FROM boletos WHERE conta_id = ? AND ' +
      'ltrim(nosso_numero, ''0'') = ltrim(?, ''0'')', [JStr(Conta, 'id'), JStr(Tit, 'nosso_numero')]) > 0) then
      raise ApiError(409, 'nosso_numero_duplicado', Format('O nosso número %s já foi usado nesta conta de cobrança.',
        [JStr(Tit, 'nosso_numero')]));
    // código de barras e linha digitável já calculáveis (o banco confirma no registro)
    Bol := NewBoleto(Conta, False, Hook);
    try
      T := Bol.CriarTituloNaLista;
      FillTitulo(Bol, T, Tit);
      CalcularCodigos(Bol, T, CB, LD);
    finally
      Bol.Free;
    end;
    Id := NewId('bol');
    Db.BeginTx;
    try
      Db.Exec('INSERT INTO boletos (id, cpf_cnpj, conta_id, ambiente, status, referencia, nosso_numero, seu_numero, ' +
        'numero_documento, vencimento, valor, linha_digitavel, codigo_barras, titulo, pagador_email, created_at, updated_at) ' +
        'VALUES (?, ?, ?, ?, ''pendente'', NULLIF(?, ''''), NULLIF(?, ''''), NULLIF(?, ''''), NULLIF(?, ''''), ?, ?, ' +
        'NULLIF(?, ''''), NULLIF(?, ''''), ?, NULLIF(?, ''''), ?, ?)',
        [Id, Doc, JStr(Conta, 'id'), JStr(Conta, 'ambiente'), Ref, JStr(Tit, 'nosso_numero'), JStr(Tit, 'seu_numero'),
         JStr(Tit, 'numero_documento'), JStr(Tit, 'vencimento'), JFloat(Tit, 'valor'), LD, CB, Tit.AsJSON,
         JStr(JObj(Tit, 'pagador'), 'email'), NowISO, NowISO]);
      CmdId := NovoComando(Id, JStr(Conta, 'id'), 'registro', '', '');
      Db.Commit;
    except
      Db.Rollback;
      raise;
    end;
    LogInfo('boleto recebido', ['id', Id, 'cpf_cnpj', Doc, 'banco', JStr(Conta, 'banco'), 'nosso_numero', JStr(Tit, 'nosso_numero')]);
    JobId := EnqueueJob('boleto.comando', CmdId, Doc);
    WaitJob(JobId, Config.SyncWaitMs);
    SendBoleto(Res, Id);
  finally
    Data.Free;
    Tit.Free;
    Conta.Free;
  end;
end;

{ Prévia do PDF sem registrar (nosso número informado ou zero) }
procedure HandlePrevia(Req: THttpRequest; Res: THttpResponse);
var
  B, Conta, Tit: TJSONObject;
  Bol: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  F: TACBrBoletoFPDF;
  S: TMemoryStream;
  Out_: RawByteString;
begin
  B := Req.JSON;
  if (B = nil) or (JObj(B, 'titulo') = nil) then
    raise ApiError(400, 'validacao', 'Informe conta_id e titulo.');
  Conta := ContaDoPedido(B);
  Tit := nil;
  Bol := nil;
  F := nil;
  S := TMemoryStream.Create;
  try
    Tit := MontarTitulo(Conta, JObj(B, 'titulo'));
    ValidarTitulo(Tit);
    if JStr(Tit, 'nosso_numero') = '' then Tit.Strings['nosso_numero'] := '0';
    Bol := NewBoleto(Conta, False, Hook);
    T := Bol.CriarTituloNaLista;
    FillTitulo(Bol, T, Tit);
    F := TACBrBoletoFPDF.Create(nil);
    F.DirLogo := Config.BoletoLogosDir;
    F.MostrarPreview := False;
    F.MostrarSetup := False;
    F.MostrarProgresso := False;
    Bol.ACBrBoletoFC := F;
    try
      Bol.GerarPDF(S);
    except
      on E: Exception do
        raise ApiError(400, 'pdf_indisponivel', 'Não foi possível gerar o boleto: ' + FixText(E.Message));
    end;
    SetLength(Out_, S.Size);
    if S.Size > 0 then Move(S.Memory^, Out_[1], S.Size);
    Res.SendText(Out_, 'application/pdf');
  finally
    if Bol <> nil then Bol.ACBrBoletoFC := nil;
    F.Free;
    Bol.Free;
    S.Free;
    Tit.Free;
    Conta.Free;
  end;
end;

function Layout(const S: string; TemPix: Boolean): TACBrBolLayOut;
begin
  case S of
    'carne': Result := lCarne;
    'carne_a5': Result := lCarneA5;
    'fatura': Result := lFatura;
    'fatura_detalhada': Result := lFaturaDetal;
    'padrao_entrega': Result := lPadraoEntrega;
    'padrao_entrega2': Result := lPadraoEntrega2;
    'recibo_topo': Result := lReciboTopo;
    'termica_80mm': Result := lTermica80mm;
    'padrao_pix': Result := lPadraoPIX;
    'presta_servicos': Result := lPrestaServicos;
    'padrao': Result := lPadrao;
  else
    if TemPix then Result := lPadraoPIX else Result := lPadrao;
  end;
end;

function BoletoPDF(const Id: string; const LayoutPedido: string; ComLogo: Boolean): RawByteString;
var
  Row, Conta, Tit, Data: TJSONObject;
  Bol: TACBrBoleto;
  T: TACBrTitulo;
  Hook: TTokenHook;
  F: TACBrBoletoFPDF;
  S: TMemoryStream;
  Logo: string;
begin
  Row := GetBoletoRow(Id);
  Conta := nil;
  Tit := nil;
  Data := nil;
  Bol := nil;
  F := nil;
  S := TMemoryStream.Create;
  try
    if JStr(Row, 'nosso_numero') = '' then
      raise ApiError(400, 'pdf_indisponivel', 'O boleto ainda não tem nosso número (status ' + JStr(Row, 'status') + ').');
    Conta := GetContaRow(JStr(Row, 'conta_id'));
    Data := ParseJSONObject(JStr(Conta, 'data', '{}'));
    Tit := ParseJSONObject(JStr(Row, 'titulo'));
    if JStr(Row, 'pix_emv') <> '' then
    begin
      Tit.Strings['pix_emv'] := JStr(Row, 'pix_emv');
      Tit.Strings['pix_txid'] := JStr(Row, 'pix_txid');
      Tit.Strings['pix_url'] := JStr(Row, 'pix_url');
    end;
    Bol := NewBoleto(Conta, False, Hook);
    T := Bol.CriarTituloNaLista;
    FillTitulo(Bol, T, Tit);
    T.NossoNumero := JStr(Row, 'nosso_numero');
    if ComLogo then
    begin
      Logo := LogoFile(JStr(Row, 'cpf_cnpj'));
      if SameText(ExtractFileExt(Logo), '.png') then
        T.ArquivoLogoEmp := Logo;
    end;
    F := TACBrBoletoFPDF.Create(nil);
    F.DirLogo := Config.BoletoLogosDir;
    F.MostrarPreview := False;
    F.MostrarSetup := False;
    F.MostrarProgresso := False;
    F.LayOut := Layout(IfThen(LayoutPedido <> '', LayoutPedido, JStr(Data, 'layout_pdf')), JStr(Row, 'pix_emv') <> '');
    Bol.ACBrBoletoFC := F;
    try
      Bol.GerarPDF(S);
    except
      on E: Exception do
        raise ApiError(500, 'pdf_falhou', 'Não foi possível gerar o PDF: ' + FixText(E.Message));
    end;
    SetLength(Result, S.Size);
    if S.Size > 0 then Move(S.Memory^, Result[1], S.Size);
  finally
    if Bol <> nil then Bol.ACBrBoletoFC := nil;
    F.Free;
    Bol.Free;
    S.Free;
    Data.Free;
    Tit.Free;
    Conta.Free;
    Row.Free;
  end;
end;

procedure HandlePdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(BoletoPDF(Req.Param('id'), Req.Q('layout'), Req.QBool('logotipo', True)), 'application/pdf');
end;

procedure HandleGet(Req: THttpRequest; Res: THttpResponse);
begin
  SendBoleto(Res, Req.Param('id'));
end;

procedure HandleListar(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where, Doc, Conta, Status, Ref, Nosso, VDe, VAte: string;
  Rows, Items: TJSONArray;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  if Doc = '' then
    raise ApiError(400, 'validacao', 'Informe cpf_cnpj.');
  Conta := Req.Q('conta_id');
  Status := Req.Q('status');
  Ref := Req.Q('referencia');
  Nosso := Req.Q('nosso_numero');
  VDe := Req.Q('vencimento_de');
  VAte := Req.Q('vencimento_ate');
  Where := ' WHERE cpf_cnpj = ? AND (? = '''' OR conta_id = ?) AND (? = '''' OR status = ?) AND (? = '''' OR referencia = ?)' +
    ' AND (? = '''' OR nosso_numero = ?) AND (? = '''' OR vencimento >= ?) AND (? = '''' OR vencimento <= ?)';
  Total := Db.QueryInt('SELECT count(*) FROM boletos' + Where,
    [Doc, Conta, Conta, Status, Status, Ref, Ref, Nosso, Nosso, VDe, VDe, VAte, VAte]);
  Rows := Db.Query('SELECT * FROM boletos' + Where + ' ORDER BY created_at DESC LIMIT ? OFFSET ?',
    [Doc, Conta, Conta, Status, Status, Ref, Ref, Nosso, Nosso, VDe, VDe, VAte, VAte, Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(BoletoJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure SendComando(Res: THttpResponse; const Id: string; Status: Integer = 200);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM boleto_comandos WHERE id = ?', [Id]);
  if Row = nil then
    raise ApiError(404, 'comando_nao_encontrado', 'Comando não encontrado: ' + Id);
  try
    Res.SendJSON(ComandoJSON(Row, True), Status);
  finally
    Row.Free;
  end;
end;

{ Enfileira um comando sobre o boleto e espera, como a emissão }
procedure Comandar(Res: THttpResponse; const BoletoId, Tipo, Comando, Dados: string; const Permitidos: array of string);
var
  Row: TJSONObject;
  CmdId: string;
  JobId: Int64;
begin
  Row := GetBoletoRow(BoletoId);
  try
    if not AnsiMatchStr(JStr(Row, 'status'), Permitidos) then
      raise ApiError(400, 'status_invalido', Format('Comando "%s" não vale para boleto %s.', [Tipo, JStr(Row, 'status')]));
    CmdId := NovoComando(BoletoId, JStr(Row, 'conta_id'), Tipo, Comando, Dados);
    JobId := EnqueueJob('boleto.comando', CmdId, JStr(Row, 'cpf_cnpj'));
  finally
    Row.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  SendComando(Res, CmdId);
end;

procedure HandleConsulta(Req: THttpRequest; Res: THttpResponse);
begin
  Comandar(Res, Req.Param('id'), 'consulta', '', '', ['registrado', 'liquidado', 'baixado', 'erro', 'pendente']);
end;

{ Reenvia ao banco um boleto em erro ou rejeitado; "titulo" (opcional) corrige os dados antes }
procedure HandleRegistro(Req: THttpRequest; Res: THttpResponse);
var
  Row, Tit, Novo: TJSONObject;
  CmdId: string;
  JobId: Int64;
begin
  Row := GetBoletoRow(Req.Param('id'));
  Tit := nil;
  try
    if not AnsiMatchStr(JStr(Row, 'status'), ['erro', 'rejeitado']) then
      raise ApiError(400, 'status_invalido', Format('Só boletos com status erro ou rejeitado podem ser reenviados (este está %s).',
        [JStr(Row, 'status')]));
    Tit := ParseJSONObject(JStr(Row, 'titulo', '{}'));
    Novo := nil;
    if Trim(Req.Body) <> '' then
      Novo := JObj(Req.JSON, 'titulo');
    if Novo <> nil then
    begin
      if JHas(Novo, 'nosso_numero') then
        raise ApiError(400, 'validacao', 'O nosso número não pode ser trocado no reenvio; crie outro boleto.');
      DeepMerge(Tit, Novo);
      ValidarTitulo(Tit);
    end;
    Db.Exec('UPDATE boletos SET status = ''pendente'', mensagens = ''[]'', titulo = ?, vencimento = ?, valor = ?, ' +
      'seu_numero = NULLIF(?, ''''), numero_documento = NULLIF(?, ''''), pagador_email = NULLIF(?, ''''), updated_at = ? ' +
      'WHERE id = ? AND status IN (''erro'', ''rejeitado'')',
      [Tit.AsJSON, JStr(Tit, 'vencimento'), JFloat(Tit, 'valor'), JStr(Tit, 'seu_numero'), JStr(Tit, 'numero_documento'),
       JStr(JObj(Tit, 'pagador'), 'email'), NowISO, JStr(Row, 'id')]);
    CmdId := NovoComando(JStr(Row, 'id'), JStr(Row, 'conta_id'), 'registro', '', '{"reenvio":true}');
    JobId := EnqueueJob('boleto.comando', CmdId, JStr(Row, 'cpf_cnpj'));
  finally
    Tit.Free;
    Row.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  SendComando(Res, CmdId);
end;

procedure HandleBaixa(Req: THttpRequest; Res: THttpResponse);
begin
  Comandar(Res, Req.Param('id'), 'baixa', '', '', ['registrado']);
end;

procedure HandleAlteracao(Req: THttpRequest; Res: THttpResponse);
var
  B, Tit: TJSONObject;
  C: string;
begin
  B := Req.JSON;
  C := JStr(B, 'comando');
  if C = '' then
    raise ApiError(400, 'validacao', 'Informe "comando" (ex.: vencimento, valor, conceder_desconto) e, no "titulo", os campos novos.');
  OcorrenciaDoComando(C); // 400 se não existe
  Tit := JObj(B, 'titulo');
  if (C = 'vencimento') and (JStr(Tit, 'vencimento') = '') then
    raise ApiError(400, 'validacao', 'Informe titulo.vencimento.');
  if (C = 'valor') and (JFloat(Tit, 'valor') <= 0) then
    raise ApiError(400, 'validacao', 'Informe titulo.valor.');
  if Tit <> nil then JDate(Tit, 'vencimento');
  Comandar(Res, Req.Param('id'), 'alteracao', C, B.AsJSON, ['registrado']);
end;

procedure HandleComandos(Req: THttpRequest; Res: THttpResponse);
var
  Row, R: TJSONObject;
  Rows, Items: TJSONArray;
  I: Integer;
begin
  Row := GetBoletoRow(Req.Param('id'));
  Row.Free;
  Rows := Db.Query('SELECT * FROM boleto_comandos WHERE boleto_id = ? ORDER BY created_at', [Req.Param('id')]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(ComandoJSON(Rows.Objects[I], False));
  finally
    Rows.Free;
  end;
  R := TJSONObject.Create;
  R.Integers['@count'] := Items.Count;
  R.Add('data', Items);
  Res.SendJSON(R);
end;

procedure HandleComando(Req: THttpRequest; Res: THttpResponse);
begin
  SendComando(Res, Req.Param('id'));
end;

procedure HandleSincronizar(Req: THttpRequest; Res: THttpResponse);
var
  Conta, B: TJSONObject;
  CmdId: string;
  JobId: Int64;
begin
  Conta := GetContaRow(Req.Param('id'), NormalizeDoc(Req.Param('cpf_cnpj')));
  try
    B := Req.JSON;
    if B <> nil then
    begin
      JDate(B, 'de');
      JDate(B, 'ate');
    end;
    if (B <> nil) and (JStr(B, 'situacao') <> '') and not AnsiMatchStr(JStr(B, 'situacao'), ['abertos', 'baixados', 'cancelados']) then
      raise ApiError(400, 'validacao', 'situacao: abertos, baixados ou cancelados.');
    if B <> nil then
      CmdId := NovoComando('', JStr(Conta, 'id'), 'sincronizacao', '', B.AsJSON)
    else
      CmdId := NovoComando('', JStr(Conta, 'id'), 'sincronizacao', '', '');
    JobId := EnqueueJob('boleto.comando', CmdId, JStr(Conta, 'cpf_cnpj'));
  finally
    Conta.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs * 3);
  SendComando(Res, CmdId);
end;

procedure BuildEmail(const DocId: string; Opts: TJSONObject; out Assunto, Corpo: string;
  out Anexos: TMailAttachments);
var
  Row, Emp: TJSONObject;
  Nome: string;
  FmtBR: TFormatSettings;
begin
  FmtBR := DefaultFormatSettings;
  FmtBR.DecimalSeparator := ',';
  FmtBR.ThousandSeparator := '.';
  Row := GetBoletoRow(DocId);
  try
    Emp := GetEmpresa(JStr(Row, 'cpf_cnpj'));
    try
      Nome := JStr(Emp, 'nome_razao_social');
    finally
      Emp.Free;
    end;
    Assunto := Format('Boleto - %s - vencimento %s', [Nome, FormatDateTime('dd/mm/yyyy', ISOToDateTime(JStr(Row, 'vencimento'), Date))]);
    Corpo := Format('Olá,'#10#10'Segue o boleto de %s, no valor de R$ %s, com vencimento em %s.'#10#10 +
      'Linha digitável: %s'#10'%s'#10#10'O boleto em PDF está anexo.'#10,
      [Nome, FormatFloat('#,##0.00', JFloat(Row, 'valor'), FmtBR),
       FormatDateTime('dd/mm/yyyy', ISOToDateTime(JStr(Row, 'vencimento'), Date)),
       JStr(Row, 'linha_digitavel'), IfThen(JStr(Row, 'pix_emv') <> '', 'PIX copia e cola: ' + JStr(Row, 'pix_emv'), '')]);
    SetLength(Anexos, 1);
    Anexos[0].FileName := 'boleto-' + IfThen(JStr(Row, 'numero_documento') <> '', JStr(Row, 'numero_documento'), JStr(Row, 'nosso_numero')) + '.pdf';
    Anexos[0].Data := BoletoPDF(DocId, JStr(Opts, 'layout'), JBool(Opts, 'logotipo', True));
  finally
    Row.Free;
  end;
end;

procedure HandleEmail(Req: THttpRequest; Res: THttpResponse);
var
  Row, Vazio, Body: TJSONObject;
begin
  Row := GetBoletoRow(Req.Param('id'));
  Vazio := TJSONObject.Create;
  try
    if JStr(Row, 'status') <> 'registrado' then
      raise ApiError(400, 'boleto_nao_registrado', 'Só boleto registrado (em aberto) é enviado por e-mail.');
    // corpo opcional: sem ele vai para o e-mail do pagador
    if Trim(Req.Body) <> '' then Body := Req.JSON else Body := Vazio;
    Res.SendJSON(QueueEmail('boleto', JStr(Row, 'id'), JStr(Row, 'cpf_cnpj'), Body, JStr(Row, 'pagador_email'),
      Req.QBool('logotipo', True), Req.Q('mensagem_rodape')));
  finally
    Vazio.Free;
    Row.Free;
  end;
end;

procedure RegisterBoletoRoutes;
begin
  RegisterJobKind('boleto.comando', @JobComando, MaxAttempts);
  RegisterEmailBuilder('boleto', @BuildEmail);

  Router.Add('GET', '/boletos/bancos', @HandleBancos, 'boleto');
  Router.Add('GET', '/empresas/{cpf_cnpj}/contas-cobranca', @HandleContasList, 'boleto');
  Router.Add('POST', '/empresas/{cpf_cnpj}/contas-cobranca', @HandleContaCreate, 'boleto');
  Router.Add('GET', '/empresas/{cpf_cnpj}/contas-cobranca/{id}', @HandleContaGet, 'boleto');
  Router.Add('PUT', '/empresas/{cpf_cnpj}/contas-cobranca/{id}', @HandleContaUpdate, 'boleto');
  Router.Add('DELETE', '/empresas/{cpf_cnpj}/contas-cobranca/{id}', @HandleContaDelete, 'boleto');
  Router.Add('POST', '/empresas/{cpf_cnpj}/contas-cobranca/{id}/sincronizacao', @HandleSincronizar, 'boleto');

  Router.Add('GET', '/boletos', @HandleListar, 'boleto');
  Router.Add('POST', '/boletos', @HandleCriar, 'boleto');
  Router.Add('POST', '/boletos/previa/pdf', @HandlePrevia, 'boleto');
  Router.Add('GET', '/boletos/comandos/{id}', @HandleComando, 'boleto');
  Router.Add('GET', '/boletos/{id}', @HandleGet, 'boleto');
  Router.Add('GET', '/boletos/{id}/pdf', @HandlePdf, 'boleto');
  Router.Add('POST', '/boletos/{id}/consulta', @HandleConsulta, 'boleto');
  Router.Add('POST', '/boletos/{id}/registro', @HandleRegistro, 'boleto');
  Router.Add('POST', '/boletos/{id}/baixa', @HandleBaixa, 'boleto');
  Router.Add('POST', '/boletos/{id}/alteracao', @HandleAlteracao, 'boleto');
  Router.Add('GET', '/boletos/{id}/comandos', @HandleComandos, 'boleto');
  Router.Add('POST', '/boletos/{id}/email', @HandleEmail, 'boleto');
end;

initialization
  InitCriticalSection(TokensLock);
  Tokens := TStringList.Create;
finalization
  Tokens.Free;
  DoneCriticalSection(TokensLock);
end.
