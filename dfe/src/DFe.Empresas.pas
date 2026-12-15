{ Endpoints de empresas da ACBr API: cadastro, certificado digital A1,
  configurações por documento (nfe, nfse, ...) e logotipo. O certificado e a
  senha (e as credenciais da prefeitura) ficam selados com DFE_SECRET_KEY. }
unit DFe.Empresas;

{$mode objfpc}{$H+}

interface

procedure RegisterEmpresaRoutes;

implementation

uses
  Classes, SysUtils, DateUtils, fpjson,
  DFe.Utils, DFe.Db, DFe.Http, DFe.Api, DFe.Log, DFe.ACBr;

const
  ConfigTipos: array[0..8] of string = ('nfe', 'nfce', 'nfse', 'cte', 'cteos', 'mdfe', 'nfcom', 'dce', 'distnfe');

function PathDoc(Req: THttpRequest): string;
begin
  Result := NormalizeDoc(Req.Param('cpf_cnpj'));
  if not IsCpfCnpj(Result) then
    raise ApiError(400, 'cpf_cnpj_invalido', 'CPF/CNPJ inválido: ' + Req.Param('cpf_cnpj'));
end;

function RequireBody(Req: THttpRequest): TJSONObject;
begin
  Result := Req.JSON;
  if Result = nil then
    raise ApiError(400, 'corpo_invalido', 'O corpo da requisição deve ser um objeto JSON.');
end;

{ Empresa }

procedure ValidateEmpresa(E: TJSONObject);
var
  Err: EApiError;
  End_: TJSONObject;
  procedure Need(O: TJSONObject; const Name, Path: string);
  begin
    if (O = nil) or (Trim(JStr(O, Name)) = '') then
      Err.AddDetail('O campo ' + Path + ' é obrigatório.');
  end;
begin
  Err := ApiError(400, 'validacao', 'Dados da empresa inválidos.');
  if not IsCpfCnpj(NormalizeDoc(JStr(E, 'cpf_cnpj'))) then
    Err.AddDetail('cpf_cnpj inválido.');
  Need(E, 'nome_razao_social', 'nome_razao_social');
  Need(E, 'email', 'email');
  End_ := JObj(E, 'endereco');
  if End_ = nil then
    Err.AddDetail('O campo endereco é obrigatório.')
  else
  begin
    Need(End_, 'logradouro', 'endereco.logradouro');
    Need(End_, 'numero', 'endereco.numero');
    Need(End_, 'bairro', 'endereco.bairro');
    Need(End_, 'codigo_municipio', 'endereco.codigo_municipio');
    Need(End_, 'uf', 'endereco.uf');
    Need(End_, 'cep', 'endereco.cep');
  end;
  if Err.Details.Count > 0 then
    raise Err;
  Err.Free;
end;

{ Só os campos do schema Empresa, normalizados }
function CleanEmpresa(Src: TJSONObject; const CpfCnpj: string): TJSONObject;
const
  Fields: array[0..5] of string = ('inscricao_estadual', 'inscricao_municipal', 'nome_razao_social',
    'nome_fantasia', 'fone', 'email');
  EndFields: array[0..9] of string = ('logradouro', 'numero', 'complemento', 'bairro', 'codigo_municipio',
    'cidade', 'uf', 'codigo_pais', 'pais', 'cep');
var
  I: Integer;
  SE, DE: TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['cpf_cnpj'] := CpfCnpj;
  for I := 0 to High(Fields) do
    if JHas(Src, Fields[I]) then
      JSetNullableStr(Result, Fields[I], Trim(JStr(Src, Fields[I])));
  SE := JObj(Src, 'endereco');
  DE := TJSONObject.Create;
  Result.Add('endereco', DE);
  if SE <> nil then
    for I := 0 to High(EndFields) do
      if JHas(SE, EndFields[I]) then
        JSetNullableStr(DE, EndFields[I], Trim(JStr(SE, EndFields[I])));
  if JStr(DE, 'uf') <> '' then DE.Strings['uf'] := UpperCase(JStr(DE, 'uf'));
  if JStr(DE, 'cep') <> '' then DE.Strings['cep'] := OnlyDigits(JStr(DE, 'cep'));
  if not JHas(DE, 'codigo_pais') then DE.Strings['codigo_pais'] := '1058';
  if not JHas(DE, 'pais') then DE.Strings['pais'] := 'Brasil';
end;

function EmpresaFromRow(Row: TJSONObject): TJSONObject;
begin
  Result := ParseJSONObject(JStr(Row, 'data'));
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['updated_at'] := JStr(Row, 'updated_at');
end;

procedure HandleListEmpresas(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where: string;
  Rows, Items: TJSONArray;
  Doc, Nome: string;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  Doc := NormalizeDoc(Req.Q('cpf_cnpj'));
  Nome := Req.Q('nome_razao_social');
  Where := ' WHERE (? = '''' OR cpf_cnpj = ?) AND (? = '''' OR nome_razao_social LIKE ''%'' || ? || ''%'')';
  Total := Db.QueryInt('SELECT count(*) FROM empresas' + Where, [Doc, Doc, Nome, Nome]);
  Rows := Db.Query('SELECT * FROM empresas' + Where + ' ORDER BY created_at LIMIT ? OFFSET ?',
    [Doc, Doc, Nome, Nome, Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(EmpresaFromRow(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure SendEmpresa(Res: THttpResponse; const CpfCnpj: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM empresas WHERE cpf_cnpj = ?', [CpfCnpj]);
  if Row = nil then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + CpfCnpj);
  try
    Res.SendJSON(EmpresaFromRow(Row));
  finally
    Row.Free;
  end;
end;

procedure HandleCreateEmpresa(Req: THttpRequest; Res: THttpResponse);
var
  B, E: TJSONObject;
  Doc: string;
begin
  B := RequireBody(Req);
  ValidateEmpresa(B);
  Doc := NormalizeDoc(JStr(B, 'cpf_cnpj'));
  if EmpresaExists(Doc) then
    raise ApiError(409, 'empresa_ja_cadastrada', 'Já existe uma empresa com o CPF/CNPJ ' + Doc + '.');
  E := CleanEmpresa(B, Doc);
  try
    Db.Exec('INSERT INTO empresas (cpf_cnpj, data, nome_razao_social, created_at, updated_at) VALUES (?, ?, ?, ?, ?)',
      [Doc, E.AsJSON, JStr(E, 'nome_razao_social'), NowISO, NowISO]);
  finally
    E.Free;
  end;
  LogInfo('empresa criada', ['cpf_cnpj', Doc, 'client_id', Req.ClientId]);
  SendEmpresa(Res, Doc);
end;

procedure HandleGetEmpresa(Req: THttpRequest; Res: THttpResponse);
begin
  SendEmpresa(Res, PathDoc(Req));
end;

procedure HandlePutEmpresa(Req: THttpRequest; Res: THttpResponse);
var
  B, E: TJSONObject;
  Doc: string;
begin
  Doc := PathDoc(Req);
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  B := RequireBody(Req);
  if not JHas(B, 'cpf_cnpj') then
    B.Strings['cpf_cnpj'] := Doc;
  ValidateEmpresa(B);
  if NormalizeDoc(JStr(B, 'cpf_cnpj')) <> Doc then
    raise ApiError(400, 'cpf_cnpj_divergente', 'O cpf_cnpj do corpo difere do da URL.');
  E := CleanEmpresa(B, Doc);
  try
    Db.Exec('UPDATE empresas SET data = ?, nome_razao_social = ?, updated_at = ? WHERE cpf_cnpj = ?',
      [E.AsJSON, JStr(E, 'nome_razao_social'), NowISO, Doc]);
  finally
    E.Free;
  end;
  SendEmpresa(Res, Doc);
end;

procedure HandleDeleteEmpresa(Req: THttpRequest; Res: THttpResponse);
var
  Doc: string;
begin
  Doc := PathDoc(Req);
  if Db.Exec('DELETE FROM empresas WHERE cpf_cnpj = ?', [Doc]) = 0 then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  LogInfo('empresa removida', ['cpf_cnpj', Doc, 'client_id', Req.ClientId]);
  Res.NoContent;
end;

{ Certificado }

function CertFromRow(Row: TJSONObject): TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['serial_number'] := JStr(Row, 'serial_number');
  Result.Strings['issuer_name'] := JStr(Row, 'issuer_name');
  Result.Strings['not_valid_before'] := JStr(Row, 'not_valid_before');
  Result.Strings['not_valid_after'] := JStr(Row, 'not_valid_after');
  Result.Strings['thumbprint'] := JStr(Row, 'thumbprint');
  Result.Strings['subject_name'] := JStr(Row, 'subject_name');
  Result.Strings['cpf_cnpj'] := JStr(Row, 'cert_cpf_cnpj');
  Result.Strings['nome_razao_social'] := JStr(Row, 'nome_razao_social');
end;

procedure SendCertificado(Res: THttpResponse; const Doc: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM certificados WHERE cpf_cnpj = ?', [Doc]);
  if Row = nil then
    raise ApiError(404, 'certificado_nao_encontrado', 'A empresa ' + Doc + ' não tem certificado cadastrado.');
  try
    Res.SendJSON(CertFromRow(Row));
  finally
    Row.Free;
  end;
end;

procedure SaveCertificado(const Doc: string; const Pfx: RawByteString; const Senha: string);
var
  Info: TCertInfo;
begin
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  if Pfx = '' then
    raise ApiError(400, 'certificado_obrigatorio', 'Envie o certificado (.pfx/.p12).');
  Info := ReadCertificate(Pfx, Senha);
  if Info.NotAfter < Now then
    raise ApiError(400, 'certificado_vencido', 'O certificado venceu em ' + DateTimeToISO(Info.NotAfter) + '.');
  // e-CNPJ de outra raiz não assina pela empresa (e-CPF de pessoa física é aceito quando é a própria)
  if (Length(Info.CpfCnpj) = 14) and (Length(Doc) = 14) and (Copy(Info.CpfCnpj, 1, 8) <> Copy(Doc, 1, 8)) then
    raise ApiError(400, 'certificado_divergente', 'O certificado é do CNPJ ' + Info.CpfCnpj +
      ', de outra empresa que não ' + Doc + '.');
  Db.Exec('INSERT OR REPLACE INTO certificados (cpf_cnpj, id, pfx_sealed, senha_sealed, serial_number, issuer_name, ' +
    'subject_name, not_valid_before, not_valid_after, thumbprint, cert_cpf_cnpj, nome_razao_social, created_at) ' +
    'VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)',
    [Doc, NewId('cert'), Seal(Pfx), Seal(Senha), Info.SerialNumber, Info.IssuerName, Info.SubjectName,
     DateTimeToISO(Info.NotBefore), DateTimeToISO(Info.NotAfter), Info.Thumbprint, Info.CpfCnpj,
     Info.RazaoSocial, NowISO]);
  LogInfo('certificado cadastrado', ['cpf_cnpj', Doc, 'serial', Info.SerialNumber,
    'not_valid_after', DateTimeToISO(Info.NotAfter)]);
end;

procedure HandleGetCertificado(Req: THttpRequest; Res: THttpResponse);
begin
  SendCertificado(Res, PathDoc(Req));
end;

procedure HandlePutCertificado(Req: THttpRequest; Res: THttpResponse);
var
  B: TJSONObject;
  Doc: string;
begin
  Doc := PathDoc(Req);
  B := RequireBody(Req);
  SaveCertificado(Doc, Base64Decode(JStr(B, 'certificado')), JStr(B, 'password'));
  SendCertificado(Res, Doc);
end;

procedure HandleUploadCertificado(Req: THttpRequest; Res: THttpResponse);
var
  Doc, Senha: string;
  P: TMultipartPart;
begin
  Doc := PathDoc(Req);
  P := Req.Part('Input');
  if P = nil then P := Req.Part('file');
  if P = nil then P := Req.Part('certificado');
  if P = nil then
    raise ApiError(400, 'certificado_obrigatorio', 'Envie o arquivo no campo multipart "Input".');
  Senha := Req.Q('password');
  if Req.Part('password') <> nil then
    Senha := Req.Part('password').Data
  else if Req.Part('senha') <> nil then
    Senha := Req.Part('senha').Data;
  SaveCertificado(Doc, P.Data, Senha);
  SendCertificado(Res, Doc);
end;

procedure HandleDeleteCertificado(Req: THttpRequest; Res: THttpResponse);
var
  Doc: string;
begin
  Doc := PathDoc(Req);
  if Db.Exec('DELETE FROM certificados WHERE cpf_cnpj = ?', [Doc]) = 0 then
    raise ApiError(404, 'certificado_nao_encontrado', 'A empresa ' + Doc + ' não tem certificado cadastrado.');
  LogInfo('certificado removido', ['cpf_cnpj', Doc]);
  Res.NoContent;
end;

procedure HandleListCertificados(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where, Limit, Now_: string;
  Rows, Items: TJSONArray;
  Total: Int64;
  I: Integer;
begin
  Page := ReadPage(Req);
  Now_ := NowISO;
  Where := ' WHERE 1 = 1';
  // as datas são ISO com o mesmo fuso, então a comparação de texto vale
  if not Req.QBool('include_expired', False) then
    Where := Where + ' AND not_valid_after >= ''' + Now_ + '''';
  if Req.HasQ('expires_in') then
  begin
    Limit := DateTimeToISO(IncDay(Now, Req.QInt('expires_in', 30)));
    Where := Where + ' AND not_valid_after <= ''' + Limit + '''';
  end;
  Total := Db.QueryInt('SELECT count(*) FROM certificados' + Where, []);
  Rows := Db.Query('SELECT * FROM certificados' + Where + ' ORDER BY not_valid_after LIMIT ? OFFSET ?',
    [Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
    begin
      Items.Add(CertFromRow(Rows.Objects[I]));
      // na listagem, o cpf_cnpj é o da empresa
      TJSONObject(Items.Items[Items.Count - 1]).Strings['cpf_cnpj'] := JStr(Rows.Objects[I], 'cpf_cnpj');
    end;
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

{ Configurações }

function TipoFromPath(Req: THttpRequest): string;
var
  P: string;
  I: Integer;
begin
  P := Req.Path;
  while (P <> '') and (P[Length(P)] = '/') do Delete(P, Length(P), 1);
  Result := Copy(P, LastDelimiter('/', P) + 1, MaxInt);
  for I := 0 to High(ConfigTipos) do
    if ConfigTipos[I] = Result then Exit;
  raise ApiError(404, 'nao_encontrado', 'Configuração desconhecida: ' + Result);
end;

{ O que volta ao cliente: os segredos da prefeitura não saem }
function PublicConfig(C: TJSONObject): TJSONObject;
var
  Pref: TJSONObject;
begin
  Result := TJSONObject(C.Clone);
  Pref := JObj(Result, 'prefeitura');
  if Pref <> nil then
  begin
    if Pref.IndexOfName('senha') >= 0 then Pref.Delete('senha');
    if Pref.IndexOfName('token') >= 0 then Pref.Delete('token');
  end;
end;

procedure HandleGetConfig(Req: THttpRequest; Res: THttpResponse);
var
  Doc, Tipo: string;
  C: TJSONObject;
begin
  Doc := PathDoc(Req);
  Tipo := TipoFromPath(Req);
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  if Db.QueryInt('SELECT count(*) FROM empresa_configs WHERE cpf_cnpj = ? AND tipo = ?', [Doc, Tipo]) = 0 then
    raise ApiError(404, 'configuracao_nao_encontrada', 'A empresa ' + Doc + ' não tem configuração de ' + Tipo + '.');
  C := GetEmpresaConfig(Doc, Tipo);
  try
    Res.SendJSON(PublicConfig(C));
  finally
    C.Free;
  end;
end;

procedure HandlePutConfig(Req: THttpRequest; Res: THttpResponse);
var
  Doc, Tipo, Amb: string;
  B, Old, NewC, Pref, OldPref, Rps: TJSONObject;
begin
  Doc := PathDoc(Req);
  Tipo := TipoFromPath(Req);
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  B := RequireBody(Req);
  Amb := JStr(B, 'ambiente');
  if (Amb <> 'homologacao') and (Amb <> 'producao') then
    raise ApiError(400, 'ambiente_invalido', 'ambiente deve ser "homologacao" ou "producao".');
  NewC := TJSONObject(B.Clone);
  Old := GetEmpresaConfig(Doc, Tipo);
  try
    if Tipo = 'nfe' then
    begin
      if not JHas(NewC, 'CRT') then NewC.Integers['CRT'] := 3;
      if not (JInt(NewC, 'CRT') in [1..4]) then
        raise ApiError(400, 'crt_invalido', 'CRT deve ser 1, 2, 3 ou 4.');
    end
    else if Tipo = 'nfse' then
    begin
      if not JHas(NewC, 'numeracao_automatica') then NewC.Booleans['numeracao_automatica'] := True;
      if not JHas(NewC, 'incentivo_fiscal') then NewC.Booleans['incentivo_fiscal'] := False;
      // senha e token da prefeitura: selados; ausentes = mantém os de antes
      Pref := JObj(NewC, 'prefeitura');
      OldPref := JObj(Old, 'prefeitura');
      if Pref <> nil then
      begin
        if JStr(Pref, 'senha') <> '' then
          Pref.Strings['senha'] := Seal(JStr(Pref, 'senha'))
        else if (OldPref <> nil) and (JStr(OldPref, 'senha') <> '') and not JHas(Pref, 'senha') then
          Pref.Strings['senha'] := JStr(OldPref, 'senha');
        if JStr(Pref, 'token') <> '' then
          Pref.Strings['token'] := Seal(JStr(Pref, 'token'))
        else if (OldPref <> nil) and (JStr(OldPref, 'token') <> '') and not JHas(Pref, 'token') then
          Pref.Strings['token'] := JStr(OldPref, 'token');
      end;
      // a numeração do RPS/DPS segue a nossa quando o cliente não manda outra
      Rps := JObj(NewC, 'rps');
      if (Rps = nil) and (JObj(Old, 'rps') <> nil) then
        NewC.Add('rps', JObj(Old, 'rps').Clone);
    end;
    Db.Exec('INSERT OR REPLACE INTO empresa_configs (cpf_cnpj, tipo, data, updated_at) VALUES (?, ?, ?, ?)',
      [Doc, Tipo, NewC.AsJSON, NowISO]);
    Res.SendJSON(PublicConfig(NewC));
  finally
    NewC.Free;
    Old.Free;
  end;
end;

{ Logotipo }

procedure HandleGetLogo(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT content_type, data_b64 FROM logotipos WHERE cpf_cnpj = ?', [PathDoc(Req)]);
  if Row = nil then
    raise ApiError(404, 'logotipo_nao_encontrado', 'A empresa não tem logotipo.');
  try
    Res.SendText(Base64Decode(JStr(Row, 'data_b64')), JStr(Row, 'content_type'));
  finally
    Row.Free;
  end;
end;

procedure HandlePutLogo(Req: THttpRequest; Res: THttpResponse);
var
  Doc, CT: string;
  P: TMultipartPart;
  Data: RawByteString;
begin
  Doc := PathDoc(Req);
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não encontrada: ' + Doc);
  P := Req.Part('Input');
  if P = nil then P := Req.Part('file');
  if P = nil then P := Req.Part('logotipo');
  if P <> nil then
    Data := P.Data
  else if Pos('image/', Req.ContentType) = 1 then
    Data := Req.Body
  else
    raise ApiError(400, 'logotipo_obrigatorio', 'Envie a imagem no campo multipart "Input".');
  if Length(Data) > 200 * 1024 then
    raise ApiError(400, 'logotipo_grande', 'O logotipo deve ter até 200 KB.');
  if Copy(Data, 1, 8) = #$89'PNG'#13#10#26#10 then
    CT := 'image/png'
  else if Copy(Data, 1, 3) = #$FF#$D8#$FF then
    CT := 'image/jpeg'
  else
    raise ApiError(400, 'logotipo_formato', 'O logotipo deve ser PNG ou JPEG.');
  Db.Exec('INSERT OR REPLACE INTO logotipos (cpf_cnpj, content_type, data_b64, updated_at) VALUES (?, ?, ?, ?)',
    [Doc, CT, Base64Encode(Data), NowISO]);
  Res.NoContent;
end;

procedure HandleDeleteLogo(Req: THttpRequest; Res: THttpResponse);
begin
  if Db.Exec('DELETE FROM logotipos WHERE cpf_cnpj = ?', [PathDoc(Req)]) = 0 then
    raise ApiError(404, 'logotipo_nao_encontrado', 'A empresa não tem logotipo.');
  Res.NoContent;
end;

procedure RegisterEmpresaRoutes;
var
  I: Integer;
begin
  Router.Add('GET', '/empresas', @HandleListEmpresas, 'empresa');
  Router.Add('POST', '/empresas', @HandleCreateEmpresa, 'empresa');
  Router.Add('GET', '/empresas/certificados', @HandleListCertificados, 'empresa');
  Router.Add('GET', '/empresas/{cpf_cnpj}', @HandleGetEmpresa, 'empresa');
  Router.Add('PUT', '/empresas/{cpf_cnpj}', @HandlePutEmpresa, 'empresa');
  Router.Add('DELETE', '/empresas/{cpf_cnpj}', @HandleDeleteEmpresa, 'empresa');
  Router.Add('GET', '/empresas/{cpf_cnpj}/certificado', @HandleGetCertificado, 'empresa');
  Router.Add('PUT', '/empresas/{cpf_cnpj}/certificado', @HandlePutCertificado, 'empresa');
  Router.Add('DELETE', '/empresas/{cpf_cnpj}/certificado', @HandleDeleteCertificado, 'empresa');
  Router.Add('PUT', '/empresas/{cpf_cnpj}/certificado/upload', @HandleUploadCertificado, 'empresa');
  Router.Add('GET', '/empresas/{cpf_cnpj}/logotipo', @HandleGetLogo, 'empresa');
  Router.Add('PUT', '/empresas/{cpf_cnpj}/logotipo', @HandlePutLogo, 'empresa');
  Router.Add('DELETE', '/empresas/{cpf_cnpj}/logotipo', @HandleDeleteLogo, 'empresa');
  for I := 0 to High(ConfigTipos) do
  begin
    Router.Add('GET', '/empresas/{cpf_cnpj}/' + ConfigTipos[I], @HandleGetConfig, 'empresa');
    Router.Add('PUT', '/empresas/{cpf_cnpj}/' + ConfigTipos[I], @HandlePutConfig, 'empresa');
  end;
end;

end.
