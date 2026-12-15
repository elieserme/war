{ Endpoints de NFS-e da ACBr API, com o ACBrNFSeX.

  O pedido (infDPS em JSON, leiaute do padrão nacional) vira o XML da DPS e é
  lido pelo ACBrNFSeX no padrão nacional. Com provedor "padrao" e município
  de provedor próprio, a nota passa ao provedor do município pelo INI do ACBr
  (GerarIni/LoadFromIni). A emissão roda na fila, como a NF-e; a numeração
  da DPS é controlada aqui quando a empresa usa numeracao_automatica. }
unit DFe.NFSe;

{$mode objfpc}{$H+}

interface

procedure RegisterNFSeRoutes;

implementation

uses
  Classes, SysUtils, DateUtils, StrUtils, IniFiles, fpjson,
  ACBrNFSeX, ACBrNFSeXNotasFiscais, ACBrNFSeXConversao, ACBrNFSeXWebserviceBase,
  ACBrNFSeXWebservicesResponse, ACBrNFSeXDANFSeFPDFClass, ACBrNFSeXParametros, ACBrDFe.Conversao,
  DFe.Utils, DFe.Config, DFe.Db, DFe.Http, DFe.Api, DFe.Log, DFe.Jobs, DFe.ACBr, DFe.Email;

const
  MaxAttempts = 6;
  NFSeNS = 'http://www.sped.fazenda.gov.br/nfse';

var
  Cidades: TStringList = nil;      // ibge=Nome|UF|Provedor
  CidadesLock: TRTLCriticalSection;
  CidadeMeta: TStringList = nil;   // ibge=JSON (cache de /nfse/cidades/{ibge})

{ ---------- cidades ---------- }

procedure LoadCidades;
var
  RS: TResourceStream;
  SL, Secs: TStringList;
  Ini: TMemIniFile;
  I: Integer;
  Prov, FileName: string;
begin
  if Cidades <> nil then Exit;
  SL := TStringList.Create;
  Secs := TStringList.Create;
  Ini := TMemIniFile.Create('');
  try
    FileName := '';
    if Config.NFSeIniDir <> '' then
      FileName := IncludeTrailingPathDelimiter(Config.NFSeIniDir) + 'ACBrNFSeXServicos.ini';
    if (FileName <> '') and FileExists(FileName) then
      SL.LoadFromFile(FileName)
    else
    begin
      RS := TResourceStream.Create(HInstance, 'ACBrNFSeXServicos', RT_RCDATA);
      try
        SL.LoadFromStream(RS);
      finally
        RS.Free;
      end;
    end;
    Ini.SetStrings(SL);
    Ini.ReadSections(Secs);
    Cidades := TStringList.Create;
    Cidades.Sorted := True;
    for I := 0 to Secs.Count - 1 do
      if (Length(Secs[I]) = 7) and (OnlyDigits(Secs[I]) = Secs[I]) then
      begin
        Prov := Trim(Ini.ReadString(Secs[I], 'Provedor', ''));
        if Prov <> '' then
          Cidades.Values[Secs[I]] := Ini.ReadString(Secs[I], 'Nome', '') + '|' +
            Ini.ReadString(Secs[I], 'UF', '') + '|' + Prov;
      end;
    CidadeMeta := TStringList.Create;
    CidadeMeta.Sorted := True;
  finally
    Ini.Free;
    Secs.Free;
    SL.Free;
  end;
  LogInfo('municípios de NFS-e carregados', ['total', Cidades.Count]);
end;

function CidadeProvedor(const Ibge: string): string;
var
  V: string;
begin
  V := Cidades.Values[Ibge];
  Result := Copy(V, RPos('|', V) + 1, MaxInt);
  if V = '' then Result := '';
end;

procedure HandleCidades(Req: THttpRequest; Res: THttpResponse);
var
  R: TJSONObject;
  A: TJSONArray;
  I: Integer;
begin
  R := TJSONObject.Create;
  A := TJSONArray.Create;
  for I := 0 to Cidades.Count - 1 do
    A.Add(Cidades.Names[I]);
  R.Integers['@count'] := Cidades.Count;
  R.Add('data', A);
  Res.SendJSON(R);
end;

function TemURL(W: TWebserviceInfo): Boolean;
begin
  Result := (W.Recepcionar <> '') or (W.RecepcionarSincrono <> '') or (W.GerarNFSe <> '');
end;

procedure HandleCidade(Req: THttpRequest; Res: THttpResponse);
var
  Ibge, V, Cached: string;
  Parts: TStringArray;
  R: TJSONObject;
  A, C: TJSONArray;
  N: TACBrNFSeX;
begin
  Ibge := OnlyDigits(Req.Param('codigo_ibge'));
  V := Cidades.Values[Ibge];
  if V = '' then
    raise ApiError(404, 'municipio_nao_atendido', 'Município sem emissão de NFS-e: ' + Ibge);
  EnterCriticalSection(CidadesLock);
  try
    Cached := CidadeMeta.Values[Ibge];
  finally
    LeaveCriticalSection(CidadesLock);
  end;
  if Cached <> '' then
  begin
    Res.SendJSON(ParseJSONObject(Cached));
    Exit;
  end;
  Parts := V.Split('|');
  R := TJSONObject.Create;
  try
    R.Strings['codigo_ibge'] := Ibge;
    R.Strings['uf'] := Parts[1];
    R.Strings['municipio'] := Parts[0];
    R.Strings['provedor'] := Parts[2];
    A := TJSONArray.Create;
    R.Add('ambientes', A);
    C := TJSONArray.Create;
    R.Add('credenciais', C);
    N := NewNFSeOffline(SameText(Parts[2], 'PadraoNacional'), StrToInt(Ibge));
    try
      if TemURL(N.Provider.ConfigWebServices.Homologacao) then A.Add('homologacao');
      if TemURL(N.Provider.ConfigWebServices.Producao) then A.Add('producao');
      with N.Configuracoes.Geral.Autenticacao do
      begin
        if RequerCertificado then C.Add('certificado');
        if RequerLogin then C.Add('login_senha');
        if RequerChaveAcesso or RequerChaveAutorizacao or RequerFraseSecreta then C.Add('token');
      end;
    finally
      N.Free;
    end;
    EnterCriticalSection(CidadesLock);
    try
      CidadeMeta.Values[Ibge] := R.AsJSON;
    finally
      LeaveCriticalSection(CidadesLock);
    end;
    Res.SendJSON(R);
    R := nil;
  finally
    R.Free;
  end;
end;

{ ---------- JSON da DPS -> XML ---------- }

function XmlEsc(const S: string): string;
begin
  Result := StringReplace(S, '&', '&amp;', [rfReplaceAll]);
  Result := StringReplace(Result, '<', '&lt;', [rfReplaceAll]);
  Result := StringReplace(Result, '>', '&gt;', [rfReplaceAll]);
  Result := StringReplace(Result, '"', '&quot;', [rfReplaceAll]);
end;

function ScalarText(const Name: string; D: TJSONData): string;
var
  FS: TFormatSettings;
begin
  case D.JSONType of
    jtNumber:
      if (D is TJSONFloatNumber) and (Name <> '') and (Name[1] in ['v', 'p']) then
      begin
        // valores (v*) e alíquotas (p*): duas casas, como pede o XSD
        FS := DefaultFormatSettings;
        FS.DecimalSeparator := '.';
        Result := FormatFloat('0.00', D.AsFloat, FS);
      end
      else if D is TJSONFloatNumber then
        Result := FloatToJSONText(D.AsFloat)
      else
        Result := IntToStr(D.AsInt64);
    jtBoolean:
      if D.AsBoolean then Result := '1' else Result := '0';
  else
    Result := D.AsString;
  end;
end;

function DpsId(Inf: TJSONObject): string;
var
  Prest: TJSONObject;
  Doc, TpInsc: string;
begin
  Prest := JObj(Inf, 'prest');
  Doc := JStr(Prest, 'CNPJ');
  TpInsc := '2';
  if Doc = '' then
  begin
    Doc := JStr(Prest, 'CPF');
    TpInsc := '1';
  end;
  Result := 'DPS' + Format('%.7d', [StrToInt64Def(JStr(Inf, 'cLocEmi'), 0)]) + TpInsc +
    StringOfChar('0', 14 - Length(Doc)) + Doc +
    Format('%.5d', [StrToInt64Def(OnlyDigits(JStr(Inf, 'serie')), 0)]) +
    Format('%.15d', [StrToInt64Def(JStr(Inf, 'nDPS'), 0)]);
end;

{ Ordem dos filhos exigida pelo XSD da DPS; o que não estiver listado vai ao fim }
function SchemaOrder(const Name: string): string;
begin
  case Name of
    'infDPS': Result := 'tpAmb,dhEmi,verAplic,serie,nDPS,dCompet,tpEmit,cMotivoEmisTI,chNFSeRej,cLocEmi,subst,prest,toma,interm,serv,valores,IBSCBS';
    'prest', 'toma', 'interm': Result := 'CNPJ,CPF,NIF,cNaoNIF,CAEPF,IM,xNome,end,fone,email,regTrib';
    'regTrib': Result := 'opSimpNac,regApTribSN,regEspTrib';
    'end': Result := 'endNac,endExt,xLgr,nro,xCpl,xBairro';
    'serv': Result := 'locPrest,cServ,comExt,lsadppu,obra,atvEvento,explRod,infoCompl';
    'cServ': Result := 'cTribNac,cTribMun,xDescServ,cNBS,cIntContrib';
    'valores': Result := 'vServPrest,vDescCondIncond,vDedRed,trib';
    'vServPrest': Result := 'vReceb,vServ';
    'trib': Result := 'tribMun,tribFed,totTrib';
    'tribMun': Result := 'tribISSQN,cPaisResult,tpImunidade,exigSusp,BM,tpRetISSQN,pAliq';
  else
    Result := '';
  end;
end;

procedure ToXml(const Name: string; D: TJSONData; SB: TStringBuilder);
var
  I: Integer;
  O: TJSONObject;
  Order: TStringArray;
  Done: TStringList;
  procedure Child(const N: string);
  begin
    if (Done.IndexOf(N) < 0) and (O.IndexOfName(N) >= 0) then
    begin
      Done.Add(N);
      ToXml(N, O.Elements[N], SB);
    end;
  end;
begin
  case D.JSONType of
    jtNull: ;
    jtArray:
      for I := 0 to D.Count - 1 do
        ToXml(Name, D.Items[I], SB);
    jtObject:
      begin
        O := TJSONObject(D);
        if Name = 'infDPS' then
          SB.Append('<infDPS Id="').Append(DpsId(O)).Append('">')
        else
          SB.Append('<').Append(Name).Append('>');
        Order := SchemaOrder(Name).Split(',');
        Done := TStringList.Create;
        try
          for I := 0 to High(Order) do
            if Order[I] <> '' then Child(Order[I]);
          for I := 0 to O.Count - 1 do
            Child(O.Names[I]);
        finally
          Done.Free;
        end;
        SB.Append('</').Append(Name).Append('>');
      end;
  else
    SB.Append('<').Append(Name).Append('>').Append(XmlEsc(ScalarText(Name, D))).Append('</').Append(Name).Append('>');
  end;
end;

function DpsXml(Inf: TJSONObject): string;
var
  SB: TStringBuilder;
  I: Integer;
begin
  SB := TStringBuilder.Create;
  try
    SB.Append('<DPS xmlns="').Append(NFSeNS).Append('" versao="').Append(Config.NFSeNacionalVersao).Append('">');
    ToXml('infDPS', Inf, SB);
    SB.Append('</DPS>');
    Result := SB.ToString;
  finally
    SB.Free;
  end;
end;

{ ---------- montagem do pedido ---------- }

function PrestDoc(Inf: TJSONObject): string;
var
  Prest: TJSONObject;
begin
  Prest := JObj(Inf, 'prest');
  if Prest = nil then
    raise ApiError(400, 'validacao', 'O grupo infDPS.prest é obrigatório.');
  Result := NormalizeDoc(JStr(Prest, 'CNPJ'));
  if Result = '' then Result := NormalizeDoc(JStr(Prest, 'CPF'));
  if not IsCpfCnpj(Result) then
    raise ApiError(400, 'validacao', 'Informe infDPS.prest.CNPJ (ou CPF).');
end;

procedure SetIfMissing(O: TJSONObject; const Name, Value: string);
begin
  if (Value <> '') and (Trim(JStr(O, Name)) = '') then
    O.Strings[Name] := Value;
end;

{ Reserva o próximo número da DPS (numeracao_automatica) }
procedure ReservarNumero(const CpfCnpj: string; out Serie, Numero: string);
var
  Cfg, Rps: TJSONObject;
  N: Int64;
begin
  Db.BeginTx;
  try
    Cfg := GetEmpresaConfig(CpfCnpj, 'nfse');
    try
      Rps := JObj(Cfg, 'rps');
      if Rps = nil then
      begin
        Rps := TJSONObject.Create;
        Cfg.Add('rps', Rps);
      end;
      Serie := JStr(Rps, 'serie', '1');
      if Serie = '' then Serie := '1';
      N := JInt(Rps, 'numero', 0);
      if N <= 0 then
        N := Db.QueryInt('SELECT coalesce(max(CAST(numero_dps AS INTEGER)), 0) FROM nfse WHERE cpf_cnpj = ? AND serie_dps = ?',
          [CpfCnpj, Serie]) + 1;
      Numero := IntToStr(N);
      Rps.Strings['serie'] := Serie;
      Rps.Int64s['numero'] := N + 1;
      if not JHas(Cfg, 'ambiente') then Cfg.Strings['ambiente'] := 'homologacao';
      Db.Exec('INSERT OR REPLACE INTO empresa_configs (cpf_cnpj, tipo, data, updated_at) VALUES (?, ''nfse'', ?, ?)',
        [CpfCnpj, Cfg.AsJSON, NowISO]);
    finally
      Cfg.Free;
    end;
    Db.Commit;
  except
    Db.Rollback;
    raise;
  end;
end;

{ Completa a DPS com o cadastro e a configuração da empresa (como a ACBr API) }
procedure CompleteInfDPS(Inf: TJSONObject; const CpfCnpj, Amb: string);
var
  Emp, Cfg, End_, Prest, RegTrib, CfgReg: TJSONObject;
  Serie, Numero: string;
begin
  Emp := GetEmpresa(CpfCnpj);
  Cfg := GetEmpresaConfig(CpfCnpj, 'nfse');
  try
    End_ := JObj(Emp, 'endereco');
    if Amb = 'producao' then Inf.Integers['tpAmb'] := 1 else Inf.Integers['tpAmb'] := 2;
    if JStr(Inf, 'dhEmi') = '' then
      Inf.Strings['dhEmi'] := NowISO;
    SetIfMissing(Inf, 'verAplic', 'dfe');
    if not JHas(Inf, 'tpEmit') then Inf.Integers['tpEmit'] := 1;
    SetIfMissing(Inf, 'cLocEmi', JStr(End_, 'codigo_municipio'));
    if JStr(Inf, 'dCompet') = '' then
      Inf.Strings['dCompet'] := Copy(JStr(Inf, 'dhEmi'), 1, 10);
    if JStr(Inf, 'nDPS') = '' then
    begin
      if not JBool(Cfg, 'numeracao_automatica', True) then
        raise ApiError(400, 'validacao', 'Informe infDPS.serie e infDPS.nDPS (numeração automática desligada).');
      ReservarNumero(CpfCnpj, Serie, Numero);
      Inf.Strings['serie'] := Serie;
      Inf.Strings['nDPS'] := Numero;
    end
    else if JStr(Inf, 'serie') = '' then
      Inf.Strings['serie'] := '1';
    // ordem do schema: tpAmb, dhEmi, verAplic, serie, nDPS, dCompet, tpEmit, ..., cLocEmi
    Prest := JObj(Inf, 'prest');
    SetIfMissing(Prest, 'IM', OnlyDigits(JStr(Emp, 'inscricao_municipal')));
    SetIfMissing(Prest, 'fone', OnlyDigits(JStr(Emp, 'fone')));
    SetIfMissing(Prest, 'email', JStr(Emp, 'email'));
    RegTrib := JObj(Prest, 'regTrib');
    if RegTrib = nil then
    begin
      RegTrib := TJSONObject.Create;
      Prest.Add('regTrib', RegTrib);
    end;
    CfgReg := JObj(Cfg, 'regTrib');
    if not JHas(RegTrib, 'opSimpNac') then
      RegTrib.Integers['opSimpNac'] := JInt(CfgReg, 'opSimpNac', 1);
    if not JHas(RegTrib, 'regApTribSN') and (JInt(RegTrib, 'opSimpNac') = 3) and JHas(CfgReg, 'regApTribSN')
      and not (CfgReg.Find('regApTribSN') is TJSONNull) then
      RegTrib.Integers['regApTribSN'] := JInt(CfgReg, 'regApTribSN', 1);
    if not JHas(RegTrib, 'regEspTrib') then
      RegTrib.Integers['regEspTrib'] := JInt(CfgReg, 'regEspTrib', 0);
  finally
    Emp.Free;
    Cfg.Free;
  end;
end;

function UsaNacional(const Provedor: string; CodMun: Integer): Boolean;
begin
  Result := (LowerCase(Provedor) = 'nacional') or SameText(CidadeProvedor(Format('%.7d', [CodMun])), 'PadraoNacional');
end;

function EmpresaCodMun(const CpfCnpj: string): Integer;
var
  Emp: TJSONObject;
begin
  Emp := GetEmpresa(CpfCnpj);
  try
    Result := StrToIntDef(JStr(JObj(Emp, 'endereco'), 'codigo_municipio'), 0);
  finally
    Emp.Free;
  end;
end;

{ Carrega a DPS no componente certo: padrão nacional ou provedor do município }
{ Ajustes da conversão para o provedor municipal: item da LC 116 no formato
  "01.01" e, por cima, o que o pedido trouxer em "ini" (seção -> chave -> valor) }
function AjustarIni(const Ini, Request: string): string;
var
  M: TMemIniFile;
  SL: TStringList;
  Req, Extra, Sec, Inf: TJSONObject;
  Item: string;
  I, J: Integer;
begin
  M := TMemIniFile.Create('');
  SL := TStringList.Create;
  Req := nil;
  try
    SL.Text := Ini;
    M.SetStrings(SL);
    Item := OnlyDigits(M.ReadString('Servico', 'ItemListaServico', ''));
    if Length(Item) >= 4 then
      M.WriteString('Servico', 'ItemListaServico', Copy(Item, 1, 2) + '.' + Copy(Item, 3, 2));
    if Request <> '' then
    begin
      Req := ParseJSONObject(Request);
      // datas no formato que o LerIni do ACBr espera (StringToDateTimeDef)
      Inf := JObj(Req, 'infDPS');
      if JStr(Inf, 'dhEmi') <> '' then
        M.WriteString('IdentificacaoRps', 'DataEmissao', DateTimeToStr(ISOToDateTime(JStr(Inf, 'dhEmi'), Now)));
      if JStr(Inf, 'dCompet') <> '' then
        M.WriteString('IdentificacaoRps', 'Competencia', DateToStr(ISOToDateTime(JStr(Inf, 'dCompet'), Date)));
      Extra := JObj(Req, 'ini');
      if Extra <> nil then
        for I := 0 to Extra.Count - 1 do
          if Extra.Items[I] is TJSONObject then
          begin
            Sec := TJSONObject(Extra.Items[I]);
            for J := 0 to Sec.Count - 1 do
              M.WriteString(Extra.Names[I], Sec.Names[J], ScalarText('', Sec.Items[J]));
          end;
    end;
    SL.Clear;
    M.GetStrings(SL);
    Result := SL.Text;
  finally
    Req.Free;
    SL.Free;
    M.Free;
  end;
end;

function CarregarNFSe(const CpfCnpj, Amb, Provedor, XmlDps, Request: string; WithCert: Boolean): TACBrNFSeX;
var
  Nac: TACBrNFSeX;
  CodMun: Integer;
  Ini: string;
begin
  CodMun := EmpresaCodMun(CpfCnpj);
  if UsaNacional(Provedor, CodMun) then
  begin
    if WithCert then
      Result := NewNFSe(CpfCnpj, Amb, True, CodMun)
    else
      Result := NewNFSeOffline(True, CodMun);
    try
      Result.NotasFiscais.LoadFromString(XmlDps, False);
    except
      Result.Free;
      raise;
    end;
    Exit;
  end;
  if CidadeProvedor(Format('%.7d', [CodMun])) = '' then
    raise ApiError(400, 'municipio_nao_atendido', 'O município da empresa não tem provedor de NFS-e conhecido.');
  Nac := NewNFSeOffline(True, CodMun);
  try
    Nac.NotasFiscais.LoadFromString(XmlDps, False);
    Ini := AjustarIni(Nac.NotasFiscais.GerarIni, Request);
  finally
    Nac.Free;
  end;
  if WithCert then
    Result := NewNFSe(CpfCnpj, Amb, False, CodMun)
  else
    Result := NewNFSeOffline(False, CodMun);
  try
    Result.NotasFiscais.LoadFromIni(Ini);
  except
    Result.Free;
    raise;
  end;
end;

{ ---------- JSON de saída ---------- }

function GetNFSeRow(const Id: string): TJSONObject;
begin
  Result := Db.QueryOne('SELECT * FROM nfse WHERE id = ?', [Id]);
  if Result = nil then
    raise ApiError(404, 'nfse_nao_encontrada', 'NFS-e não encontrada: ' + Id);
end;

function NfseJSON(Row: TJSONObject): TJSONObject;
var
  Dps: TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['status'] := JStr(Row, 'status');
  JSetNullableStr(Result, 'numero', JStr(Row, 'numero'));
  JSetNullableStr(Result, 'codigo_verificacao', JStr(Row, 'codigo_verificacao'));
  JSetNullableStr(Result, 'link_url', JStr(Row, 'link_url'));
  JSetNullableStr(Result, 'data_emissao', JStr(Row, 'data_emissao'));
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  JSetNullableStr(Result, 'referencia', JStr(Row, 'referencia'));
  Dps := TJSONObject.Create;
  Dps.Strings['serie'] := JStr(Row, 'serie_dps');
  Dps.Strings['nDPS'] := JStr(Row, 'numero_dps');
  Result.Add('DPS', Dps);
  if JStr(Row, 'cancelamento') <> '' then
    Result.Add('cancelamento', ParseJSONObject(JStr(Row, 'cancelamento')))
  else
    Result.Add('cancelamento', TJSONNull.Create);
  if JStr(Row, 'mensagens') <> '' then
    Result.Add('mensagens', GetJSON(JStr(Row, 'mensagens')))
  else
    Result.Add('mensagens', TJSONArray.Create);
  Result.Add('declaracao_prestacao_servico', TJSONNull.Create);
end;

procedure SendNFSe(Res: THttpResponse; const Id: string);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Id);
  try
    Res.SendJSON(NfseJSON(Row));
  finally
    Row.Free;
  end;
end;

function Mensagens(R: TNFSeWebserviceResponse): TJSONArray;
var
  M: TJSONObject;
  procedure AddList(L: TNFSeEventoCollection);
  var
    J: Integer;
  begin
    for J := 0 to L.Count - 1 do
    begin
      M := TJSONObject.Create;
      M.Strings['codigo'] := FixText(L.Items[J].Codigo);
      M.Strings['descricao'] := FixText(L.Items[J].Descricao);
      JSetNullableStr(M, 'correcao', FixText(L.Items[J].Correcao));
      Result.Add(M);
    end;
  end;
begin
  Result := TJSONArray.Create;
  AddList(R.Erros);
  AddList(R.Alertas);
end;

function MensagemUnica(const Codigo, Descricao: string): TJSONArray;
var
  M: TJSONObject;
begin
  Result := TJSONArray.Create;
  M := TJSONObject.Create;
  M.Strings['codigo'] := Codigo;
  M.Strings['descricao'] := FixText(Descricao);
  M.Add('correcao', TJSONNull.Create);
  Result.Add(M);
end;

{ ---------- jobs ---------- }

procedure SaveErro(const Id, AMsg: string);
var
  Msg: string;
  M: TJSONArray;
begin
  Msg := FixText(AMsg);
  M := MensagemUnica('erro', Msg);
  try
    Db.Exec('UPDATE nfse SET status = ''erro'', mensagens = ?, updated_at = ? WHERE id = ?', [M.AsJSON, NowISO, Id]);
  finally
    M.Free;
  end;
  LogWarn('nfse com erro', ['id', Id, 'error', Msg]);
end;

{ Falha de transporte (vale tentar de novo), não rejeição do provedor }
function IsCommMsg(const Msg: string): Boolean;
var
  M: string;
begin
  M := LowerCase(Msg);
  if Pos('url de', M) > 0 then Exit(False); // provedor sem URL para o ambiente: não adianta repetir
  Result := (Pos('erro de conex', M) > 0) or (Pos('erro http', M) > 0) or (Pos('timeout', M) > 0) or
    (Pos('tempo limite', M) > 0) or (Pos('socket', M) > 0) or (Pos('host not found', M) > 0) or
    (Pos('connection', M) > 0) or (Pos('ssl', M) > 0);
end;

function IsCommError(E: Exception): Boolean;
begin
  Result := IsCommMsg(E.Message);
end;

{ Grava a nota autorizada a partir do que está em N.NotasFiscais[0] e na resposta }
procedure SaveAutorizada(N: TACBrNFSeX; R: TNFSeWebserviceResponse; const Id: string; Nacional: Boolean;
  const Numero, CodVerif, Chave: string; Data: TDateTime);
var
  NF: TNotaFiscal;
  Num, Cod, Ch, Link, Xml: string;
  Dt: TDateTime;
  M: TJSONArray;
begin
  Num := Numero;
  Cod := CodVerif;
  Ch := Chave;
  Dt := Data;
  Link := R.Link;
  Xml := R.XmlRetorno;
  if N.NotasFiscais.Count > 0 then
  begin
    NF := N.NotasFiscais[0];
    if NF.XmlNfse <> '' then Xml := NF.XmlNfse;
    if Num = '' then Num := NF.NFSe.Numero;
    if Cod = '' then Cod := NF.NFSe.CodigoVerificacao;
    if Link = '' then Link := NF.NFSe.Link;
    if Dt = 0 then Dt := NF.NFSe.DataEmissao;
  end;
  if Nacional then
  begin
    if Ch = '' then Ch := OnlyDigits(Cod);
    if (Link = '') and (Ch <> '') then
      Link := 'https://www.nfse.gov.br/ConsultaPublica/?tpc=1&chave=' + Ch;
  end;
  M := Mensagens(R);
  try
    Db.Exec('UPDATE nfse SET status = ''autorizada'', numero = ?, codigo_verificacao = ?, link_url = NULLIF(?, ''''), ' +
      'data_emissao = NULLIF(?, ''''), chave = NULLIF(?, ''''), protocolo = NULLIF(?, ''''), xml_nfse = NULLIF(?, ''''), ' +
      'mensagens = ?, updated_at = ? WHERE id = ?',
      [Num, Cod, Link, DateTimeToISO(Dt), Ch, R.Protocolo, Xml, M.AsJSON, NowISO, Id]);
  finally
    M.Free;
  end;
  LogInfo('nfse autorizada', ['id', Id, 'numero', Num]);
end;

{ Numa nova tentativa: a DPS pode já ter virado nota }
function JaEmitida(N: TACBrNFSeX; const Row: TJSONObject; Nacional: Boolean): Boolean;
var
  R: TNFSeConsultaNFSeporRpsResponse;
begin
  Result := False;
  try
    if Nacional then
    begin
      N.ConsultarDPSPorChave(Copy(N.NotasFiscais[0].NFSe.infID.ID, 4, MaxInt));
      if N.WebService.ConsultaNFSeporRps.ChaveAcessoNacional = '' then Exit;
      N.ConsultarNFSePorChave(N.WebService.ConsultaNFSeporRps.ChaveAcessoNacional);
      if N.WebService.ConsultaNFSe.Erros.Count > 0 then Exit;
      SaveAutorizada(N, N.WebService.ConsultaNFSe, JStr(Row, 'id'), True, '', '',
        N.WebService.ConsultaNFSeporRps.ChaveAcessoNacional, 0);
      Result := True;
    end
    else
    begin
      N.ConsultarNFSePorRps(JStr(Row, 'numero_dps'), JStr(Row, 'serie_dps'), '1');
      R := N.WebService.ConsultaNFSeporRps;
      if (R.Erros.Count = 0) and (R.NumeroNota <> '') then
      begin
        SaveAutorizada(N, R, JStr(Row, 'id'), False, R.NumeroNota, R.CodigoVerificacao, '', R.Data);
        Result := True;
      end;
    end;
  except
    on E: Exception do
      LogInfo('consulta prévia da DPS falhou', ['id', JStr(Row, 'id'), 'error', E.Message]);
  end;
end;

procedure JobEmitir(Job: TJSONObject);
var
  Row: TJSONObject;
  N: TACBrNFSeX;
  Id: string;
  Attempt: Integer;
  Nacional: Boolean;
  R: TNFSeEmiteResponse;
  M: TJSONArray;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Row := Db.QueryOne('SELECT * FROM nfse WHERE id = ?', [Id]);
  if Row = nil then Exit;
  N := nil;
  try
    if JStr(Row, 'status') <> 'processando' then Exit;
    try
      Nacional := UsaNacional(JStr(Row, 'provedor'), EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
      N := CarregarNFSe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), JStr(Row, 'provedor'), JStr(Row, 'xml_dps'), JStr(Row, 'request'), True);
      if (Attempt > 1) and JaEmitida(N, Row, Nacional) then Exit;
      N.Emitir(IntToStr(JInt(Job, 'id')), meAutomatico, False);
      R := N.WebService.Emite;
      if (R.NumeroNota <> '') or (Nacional and (R.CodigoVerificacao <> '') and (R.Erros.Count = 0)) then
        SaveAutorizada(N, R, Id, Nacional, R.NumeroNota, R.CodigoVerificacao, R.ChaveNotaNacional, R.Data)
      else if R.Erros.Count > 0 then
      begin
        if (R.XmlRetorno = '') and IsCommMsg(R.Erros[0].Descricao) then
          raise EJobRetry.Create(R.Erros[0].Descricao, 0);
        M := Mensagens(R);
        try
          Db.Exec('UPDATE nfse SET status = ''negada'', mensagens = ?, xml_dps = coalesce(NULLIF(?, ''''), xml_dps), updated_at = ? WHERE id = ?',
            [M.AsJSON, N.NotasFiscais[0].XmlRps, NowISO, Id]);
        finally
          M.Free;
        end;
        LogInfo('nfse negada', ['id', Id, 'codigo', R.Erros[0].Codigo, 'motivo', R.Erros[0].Descricao]);
      end
      else if R.Protocolo <> '' then
      begin
        // lote assíncrono ainda em processamento na prefeitura
        Db.Exec('UPDATE nfse SET protocolo = ?, updated_at = ? WHERE id = ?', [R.Protocolo, NowISO, Id]);
        raise EJobRetry.Create('lote em processamento (protocolo ' + R.Protocolo + ')', 30);
      end
      else
        raise EJobRetry.Create('prefeitura sem resposta', 0);
    except
      on E: EApiError do
        SaveErro(Id, E.Message);
      on E: Exception do
      begin
        if (Attempt < MaxAttempts) and (E is EJobRetry) then
          raise;
        if (Attempt < MaxAttempts) and IsCommError(E) then
          raise EJobRetry.Create(E.Message, 0);
        SaveErro(Id, E.Message);
      end;
    end;
  finally
    N.Free;
    Row.Free;
  end;
end;

function CancelamentoJSON(const Id, Status, Codigo, Motivo: string; Msgs: TJSONArray): TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := Id;
  Result.Strings['status'] := Status;
  Result.Strings['codigo'] := Codigo;
  Result.Strings['motivo'] := Motivo;
  Result.Strings['data_hora'] := NowISO;
  if Msgs <> nil then
    Result.Add('mensagens', Msgs)
  else
    Result.Add('mensagens', TJSONArray.Create);
end;

procedure SaveCancelamento(const NfseId, Status: string; C: TJSONObject; const Xml: string);
begin
  Db.Exec('UPDATE nfse SET cancelamento = ?, xml_cancelamento = coalesce(NULLIF(?, ''''), xml_cancelamento), ' +
    'status = CASE WHEN ? = ''concluido'' THEN ''cancelada'' ELSE status END, updated_at = ? WHERE id = ?',
    [C.AsJSON, Xml, Status, NowISO, NfseId]);
end;

procedure JobCancelar(Job: TJSONObject);
var
  Row, Canc: TJSONObject;
  N: TACBrNFSeX;
  Id, Codigo, Motivo, CancId: string;
  Attempt: Integer;
  Nacional: Boolean;
  Evt: TInfEvento;
  Inf: TInfCancelamento;
  R: TNFSeWebserviceResponse;
  Ok: Boolean;
begin
  Id := JStr(Job, 'target_id');
  Attempt := JInt(Job, 'attempts', 1);
  Row := Db.QueryOne('SELECT * FROM nfse WHERE id = ?', [Id]);
  if Row = nil then Exit;
  N := nil;
  Canc := ParseJSONObject(JStr(Row, 'cancelamento', '{}'));
  try
    if JStr(Canc, 'status') <> 'pendente' then Exit;
    CancId := JStr(Canc, 'id');
    Codigo := JStr(Canc, 'codigo');
    Motivo := JStr(Canc, 'motivo');
    try
      Nacional := UsaNacional(JStr(Row, 'provedor'), EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
      if Nacional then
        N := NewNFSe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), True, EmpresaCodMun(JStr(Row, 'cpf_cnpj')))
      else
        N := NewNFSe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), False, EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
      if Nacional then
      begin
        Evt := TInfEvento.Create;
        try
          Evt.pedRegEvento.tpEvento := ACBrNFSeXConversao.teCancelamento;
          Evt.pedRegEvento.chNFSe := JStr(Row, 'chave');
          Evt.pedRegEvento.nPedRegEvento := 1;
          Evt.pedRegEvento.cMotivo := StrToIntDef(Codigo, 9);
          Evt.pedRegEvento.xMotivo := Motivo;
          N.EnviarEvento(Evt);
        finally
          Evt.Free;
        end;
        R := N.WebService.EnviarEvento;
      end
      else
      begin
        Inf := TInfCancelamento.Create;
        try
          Inf.NumeroNFSe := JStr(Row, 'numero');
          Inf.SerieNFSe := JStr(Row, 'serie_dps');
          Inf.ChaveNFSe := JStr(Row, 'chave');
          Inf.CodCancelamento := Codigo;
          Inf.MotCancelamento := Motivo;
          Inf.CodVerificacao := JStr(Row, 'codigo_verificacao');
          Inf.DataEmissaoNFSe := ISOToDateTime(JStr(Row, 'data_emissao'), 0);
          Inf.NumeroRps := StrToIntDef(JStr(Row, 'numero_dps'), 0);
          Inf.SerieRps := JStr(Row, 'serie_dps');
          N.CancelarNFSe(Inf);
        finally
          Inf.Free;
        end;
        R := N.WebService.CancelaNFSe;
      end;
      Ok := (R.Erros.Count = 0) and (R.Sucesso or (R.XmlRetorno <> ''));
      if Ok then
      begin
        SaveCancelamento(Id, 'concluido', CancelamentoJSON(CancId, 'concluido', Codigo, Motivo, Mensagens(R)), R.XmlRetorno);
        LogInfo('nfse cancelada', ['id', Id]);
      end
      else if (R.XmlRetorno = '') and (R.Erros.Count > 0) and (Attempt < MaxAttempts) and
        IsCommMsg(R.Erros[0].Descricao) then
        raise EJobRetry.Create(R.Erros[0].Descricao, 0)
      else
        SaveCancelamento(Id, 'rejeitado', CancelamentoJSON(CancId, 'rejeitado', Codigo, Motivo, Mensagens(R)), '');
    except
      on E: EApiError do
        SaveCancelamento(Id, 'erro', CancelamentoJSON(CancId, 'erro', Codigo, Motivo, MensagemUnica('erro', E.Message)), '');
      on E: Exception do
      begin
        if (Attempt < MaxAttempts) and ((E is EJobRetry) or IsCommError(E)) then
          raise EJobRetry.Create(E.Message, 0);
        SaveCancelamento(Id, 'erro', CancelamentoJSON(CancId, 'erro', Codigo, Motivo, MensagemUnica('erro', E.Message)), '');
      end;
    end;
  finally
    Canc.Free;
    N.Free;
    Row.Free;
  end;
end;

{ ---------- handlers ---------- }

function ReferenciaExistente(const CpfCnpj, Ref: string): string;
begin
  Result := '';
  if Ref <> '' then
    Result := Db.QueryValue('SELECT id FROM nfse WHERE cpf_cnpj = ? AND referencia = ?', [CpfCnpj, Ref], '');
end;

{ Valida e grava uma DPS; devolve o id (ou o existente pela referência) }
function CriarNFSe(B: TJSONObject; const Provedor, AmbPedido, LoteId: string; out Doc: string; out Novo: Boolean): string;
var
  Inf: TJSONObject;
  Amb, Ref, Xml: string;
  N: TACBrNFSeX;
begin
  Novo := False;
  Inf := JObj(B, 'infDPS');
  if Inf = nil then
    raise ApiError(400, 'validacao', 'Informe infDPS.');
  Doc := PrestDoc(Inf);
  if not EmpresaExists(Doc) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc);
  Amb := ResolveAmbiente(IfThen(JStr(B, 'ambiente') <> '', JStr(B, 'ambiente'), AmbPedido), Doc, 'nfse');
  Ref := Trim(JStr(B, 'referencia'));
  Result := ReferenciaExistente(Doc, Ref);
  if Result <> '' then Exit;
  if (JObj(Inf, 'serv') = nil) or (JObj(Inf, 'valores') = nil) then
    raise ApiError(400, 'validacao', 'Os grupos infDPS.serv e infDPS.valores são obrigatórios.');
  CompleteInfDPS(Inf, Doc, Amb);
  Xml := DpsXml(Inf);
  // lê a DPS no ACBr já aqui: erro de leitura volta como 400, antes da fila
  try
    N := CarregarNFSe(Doc, Amb, Provedor, Xml, B.AsJSON, False);
    N.Free;
  except
    on E: EApiError do raise;
    on E: Exception do
      raise ApiError(400, 'validacao', 'DPS inválida: ' + E.Message);
  end;
  Result := NewId('nfse');
  Db.Exec('INSERT INTO nfse (id, cpf_cnpj, ambiente, provedor, status, referencia, serie_dps, numero_dps, lote_id, ' +
    'request, xml_dps, toma_email, created_at, updated_at) VALUES (?, ?, ?, ?, ''processando'', NULLIF(?, ''''), ?, ?, ' +
    'NULLIF(?, ''''), ?, ?, NULLIF(?, ''''), ?, ?)',
    [Result, Doc, Amb, IfThen(Provedor = '', 'padrao', LowerCase(Provedor)), Ref, JStr(Inf, 'serie'), JStr(Inf, 'nDPS'),
     LoteId, B.AsJSON, Xml, JStr(JObj(Inf, 'toma'), 'email'), NowISO, NowISO]);
  Novo := True;
  LogInfo('nfse recebida', ['id', Result, 'cpf_cnpj', Doc, 'ambiente', Amb, 'nDPS', JStr(Inf, 'nDPS')]);
end;

procedure HandleEmitir(Req: THttpRequest; Res: THttpResponse);
var
  B: TJSONObject;
  Id, Doc: string;
  Novo: Boolean;
  JobId: Int64;
begin
  B := Req.JSON;
  if B = nil then
    raise ApiError(400, 'validacao', 'Corpo JSON obrigatório.');
  Id := CriarNFSe(B, JStr(B, 'provedor'), '', '', Doc, Novo);
  if Novo then
  begin
    JobId := EnqueueJob('nfse.emitir', Id, Doc);
    WaitJob(JobId, Config.SyncWaitMs);
  end;
  SendNFSe(Res, Id);
end;

procedure HandleListar(Req: THttpRequest; Res: THttpResponse);
var
  Page: TPage;
  Where, Doc, Ref, Amb, Chave, Serie: string;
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
  Chave := Req.Q('chave');
  Serie := Req.Q('serie');
  Where := ' WHERE cpf_cnpj = ? AND (? = '''' OR referencia = ?) AND (? = '''' OR ambiente = ?)' +
    ' AND (? = '''' OR chave = ?) AND (? = '''' OR serie_dps = ?)';
  Total := Db.QueryInt('SELECT count(*) FROM nfse' + Where, [Doc, Ref, Ref, Amb, Amb, Chave, Chave, Serie, Serie]);
  Rows := Db.Query('SELECT * FROM nfse' + Where + ' ORDER BY created_at DESC LIMIT ? OFFSET ?',
    [Doc, Ref, Ref, Amb, Amb, Chave, Chave, Serie, Serie, Page.Top, Page.Skip]);
  Items := TJSONArray.Create;
  try
    for I := 0 to Rows.Count - 1 do
      Items.Add(NfseJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
  Res.SendJSON(Listing(Items, Page, Total));
end;

procedure HandleConsultar(Req: THttpRequest; Res: THttpResponse);
begin
  SendNFSe(Res, Req.Param('id'));
end;

{ ---------- lotes ---------- }

function LoteStatus(const LoteId: string): string;
begin
  if Db.QueryInt('SELECT count(*) FROM nfse WHERE lote_id = ? AND status = ''processando''', [LoteId]) > 0 then
    Result := 'fila_envio'
  else if Db.QueryInt('SELECT count(*) FROM nfse WHERE lote_id = ? AND status = ''erro''', [LoteId]) > 0 then
    Result := 'erro'
  else
    Result := 'processado';
end;

function LoteJSON(Row: TJSONObject): TJSONObject;
var
  Notas, Rows: TJSONArray;
  I: Integer;
begin
  Result := TJSONObject.Create;
  Result.Strings['id'] := JStr(Row, 'id');
  Result.Strings['created_at'] := JStr(Row, 'created_at');
  Result.Strings['status'] := LoteStatus(JStr(Row, 'id'));
  JSetNullableStr(Result, 'numero', JStr(Row, 'id_lote'));
  Result.Strings['ambiente'] := JStr(Row, 'ambiente');
  JSetNullableStr(Result, 'referencia', JStr(Row, 'referencia'));
  Notas := TJSONArray.Create;
  Result.Add('notas', Notas);
  Rows := Db.Query('SELECT * FROM nfse WHERE lote_id = ? ORDER BY created_at', [JStr(Row, 'id')]);
  try
    for I := 0 to Rows.Count - 1 do
      Notas.Add(NfseJSON(Rows.Objects[I]));
  finally
    Rows.Free;
  end;
end;

procedure SendLote(Res: THttpResponse; const Id: string);
var
  Row: TJSONObject;
begin
  Row := Db.QueryOne('SELECT * FROM lotes WHERE id = ? AND tipo = ''nfse''', [Id]);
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
  B, D: TJSONObject;
  Docs: TJSONArray;
  LoteId, Doc, Doc0, Amb, Ref, Existing, Id: string;
  Ids: TStringList;
  I: Integer;
  Novo: Boolean;
  JobId: Int64;
begin
  B := Req.JSON;
  Docs := JArr(B, 'documentos');
  if (Docs = nil) or (Docs.Count = 0) or (Docs.Count > 50) then
    raise ApiError(400, 'validacao', 'Informe de 1 a 50 documentos.');
  Doc0 := '';
  for I := 0 to Docs.Count - 1 do
  begin
    if not (Docs.Items[I] is TJSONObject) or (JObj(TJSONObject(Docs.Items[I]), 'infDPS') = nil) then
      raise ApiError(400, 'validacao', Format('documentos[%d]: informe infDPS.', [I]));
    Doc := PrestDoc(JObj(TJSONObject(Docs.Items[I]), 'infDPS'));
    if (Doc0 <> '') and (Doc <> Doc0) then
      raise ApiError(400, 'validacao', 'Todos os documentos do lote devem ser do mesmo prestador.');
    Doc0 := Doc;
  end;
  if not EmpresaExists(Doc0) then
    raise ApiError(404, 'empresa_nao_encontrada', 'Empresa não cadastrada: ' + Doc0);
  Amb := ResolveAmbiente(JStr(B, 'ambiente'), Doc0, 'nfse');
  Ref := Trim(JStr(B, 'referencia'));
  if Ref <> '' then
  begin
    Existing := Db.QueryValue('SELECT id FROM lotes WHERE tipo = ''nfse'' AND cpf_cnpj = ? AND referencia = ?', [Doc0, Ref], '');
    if Existing <> '' then
    begin
      SendLote(Res, Existing);
      Exit;
    end;
  end;
  LoteId := NewId('lote');
  Ids := TStringList.Create;
  try
    Db.BeginTx;
    try
      Db.Exec('INSERT INTO lotes (id, tipo, cpf_cnpj, ambiente, status, referencia, id_lote, created_at, updated_at) ' +
        'VALUES (?, ''nfse'', ?, ?, ''pendente'', NULLIF(?, ''''), ?, ?, ?)',
        [LoteId, Doc0, Amb, Ref, IntToStr(JInt(B, 'numeroLote')), NowISO, NowISO]);
      for I := 0 to Docs.Count - 1 do
      begin
        D := TJSONObject(Docs.Items[I]);
        try
          Id := CriarNFSe(D, IfThen(JStr(D, 'provedor') <> '', JStr(D, 'provedor'), JStr(B, 'provedor')), Amb, LoteId, Doc, Novo);
        except
          on E: EApiError do
          begin
            E.Message := Format('documentos[%d]: %s', [I, E.Message]);
            raise;
          end;
        end;
        if Novo then Ids.Add(Id);
      end;
      Db.Commit;
    except
      Db.Rollback;
      raise;
    end;
    JobId := 0;
    for I := 0 to Ids.Count - 1 do
      JobId := EnqueueJob('nfse.emitir', Ids[I], Doc0);
    if JobId > 0 then
      WaitJob(JobId, Config.SyncWaitMs);
  finally
    Ids.Free;
  end;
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
  Where := ' WHERE tipo = ''nfse'' AND cpf_cnpj = ? AND (? = '''' OR referencia = ?) AND (? = '''' OR ambiente = ?)';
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

{ ---------- cancelamento ---------- }

procedure HandleCancelamentoGet(Req: THttpRequest; Res: THttpResponse); forward;

procedure HandleCancelar(Req: THttpRequest; Res: THttpResponse);
var
  Row, B, C, Old: TJSONObject;
  Codigo, Motivo: string;
  JobId: Int64;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    Old := ParseJSONObject(JStr(Row, 'cancelamento', '{}'));
    try
      if (JStr(Old, 'status') = 'pendente') or (JStr(Old, 'status') = 'concluido') then
      begin
        Res.SendJSON(TJSONObject(Old.Clone));
        Exit;
      end;
    finally
      Old.Free;
    end;
    if JStr(Row, 'status') <> 'autorizada' then
      raise ApiError(400, 'nfse_nao_autorizada', 'Só NFS-e autorizada pode ser cancelada (status ' + JStr(Row, 'status') + ').');
    B := Req.JSON;
    Codigo := JStr(B, 'codigo');
    if Codigo = '' then Codigo := '1';
    Motivo := Trim(JStr(B, 'motivo'));
    if Motivo = '' then Motivo := 'Cancelamento solicitado pelo prestador.';
    C := CancelamentoJSON(NewId('canc'), 'pendente', Codigo, Motivo, nil);
    try
      Db.Exec('UPDATE nfse SET cancelamento = ?, updated_at = ? WHERE id = ?', [C.AsJSON, NowISO, JStr(Row, 'id')]);
    finally
      C.Free;
    end;
    JobId := EnqueueJob('nfse.cancelar', JStr(Row, 'id'), JStr(Row, 'cpf_cnpj'));
  finally
    Row.Free;
  end;
  WaitJob(JobId, Config.SyncWaitMs);
  HandleCancelamentoGet(Req, Res);
end;

procedure HandleCancelamentoGet(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    if JStr(Row, 'cancelamento') = '' then
      raise ApiError(404, 'cancelamento_nao_encontrado', 'A NFS-e não tem pedido de cancelamento.');
    Res.SendJSON(ParseJSONObject(JStr(Row, 'cancelamento')));
  finally
    Row.Free;
  end;
end;

procedure HandleCancelamentoXml(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    if JStr(Row, 'xml_cancelamento') = '' then
      raise ApiError(404, 'xml_indisponivel', 'A NFS-e não tem XML de cancelamento.');
    Res.SendText(JStr(Row, 'xml_cancelamento'), 'application/xml');
  finally
    Row.Free;
  end;
end;

procedure HandleAnaliseFiscal(Req: THttpRequest; Res: THttpResponse);
begin
  raise ApiError(501, 'nao_implementado', 'Análise fiscal do cancelamento ainda não suportada.');
end;

{ ---------- XML, PDF, eventos, sincronização ---------- }

procedure HandleXml(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    if JStr(Row, 'xml_nfse') = '' then
      raise ApiError(404, 'xml_indisponivel', 'A NFS-e não tem XML (status ' + JStr(Row, 'status') + ').');
    Res.SendText(JStr(Row, 'xml_nfse'), 'application/xml');
  finally
    Row.Free;
  end;
end;

procedure HandleXmlDps(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    Res.SendText('<?xml version="1.0" encoding="UTF-8"?>' + JStr(Row, 'xml_dps'), 'application/xml');
  finally
    Row.Free;
  end;
end;

function StreamText(S: TMemoryStream): RawByteString;
begin
  SetLength(Result, S.Size);
  if S.Size > 0 then
    Move(S.Memory^, Result[1], S.Size);
end;

function DanfsePDF(const Id: string; Logo: Boolean; const Rodape: string): RawByteString;
var
  Row: TJSONObject;
  N: TACBrNFSeX;
  D: TACBrNFSeXDANFSeFPDF;
  S: TMemoryStream;
  Nacional: Boolean;
begin
  Row := GetNFSeRow(Id);
  N := nil;
  D := nil;
  S := TMemoryStream.Create;
  try
    if JStr(Row, 'xml_nfse') = '' then
      raise ApiError(400, 'pdf_indisponivel', 'O DANFSe só existe para NFS-e autorizada (status ' + JStr(Row, 'status') + ').');
    Nacional := UsaNacional(JStr(Row, 'provedor'), EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
    N := NewNFSe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), Nacional, EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
    D := TACBrNFSeXDANFSeFPDF.Create(nil);
    D.MostraPreview := False;
    D.MostraStatus := False;
    D.Cancelada := JStr(Row, 'status') = 'cancelada';
    if Logo then
      D.Logo := LogoFile(JStr(Row, 'cpf_cnpj'));
    if Rodape <> '' then D.Sistema := Rodape;
    N.DANFSE := D;
    N.NotasFiscais.LoadFromString(JStr(Row, 'xml_nfse'), False);
    N.NotasFiscais[0].ImprimirPDF(S);
    Result := StreamText(S);
  finally
    S.Free;
    if N <> nil then N.DANFSE := nil;
    D.Free;
    N.Free;
    Row.Free;
  end;
end;

procedure HandlePdf(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(DanfsePDF(Req.Param('id'), Req.QBool('logotipo', True), Req.Q('mensagem_rodape')), 'application/pdf');
end;

procedure HandleEventos(Req: THttpRequest; Res: THttpResponse);
var
  Row, C, E: TJSONObject;
  A: TJSONArray;
  R: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  A := TJSONArray.Create;
  try
    C := ParseJSONObject(JStr(Row, 'cancelamento', '{}'));
    try
      if JStr(C, 'status') = 'concluido' then
      begin
        E := TJSONObject.Create;
        E.Strings['tipo_evento'] := 'e101101';
        E.Strings['descricao'] := 'Cancelamento de NFS-e';
        E.Integers['numero_pedido'] := 1;
        E.Strings['data_hora'] := JStr(C, 'data_hora');
        E.Strings['autor_cpf_cnpj'] := JStr(Row, 'cpf_cnpj');
        JSetNullableStr(E, 'xml', JStr(Row, 'xml_cancelamento'));
        A.Add(E);
      end;
    finally
      C.Free;
    end;
    R := TJSONObject.Create;
    R.Integers['@count'] := A.Count;
    R.Add('data', A);
    A := nil;
    Res.SendJSON(R);
  finally
    A.Free;
    Row.Free;
  end;
end;

procedure HandleSincronizar(Req: THttpRequest; Res: THttpResponse);
var
  Row, R: TJSONObject;
  N: TACBrNFSeX;
  Nacional: Boolean;
begin
  Row := GetNFSeRow(Req.Param('id'));
  N := nil;
  R := TJSONObject.Create;
  try
    try
      Nacional := UsaNacional(JStr(Row, 'provedor'), EmpresaCodMun(JStr(Row, 'cpf_cnpj')));
      N := CarregarNFSe(JStr(Row, 'cpf_cnpj'), JStr(Row, 'ambiente'), JStr(Row, 'provedor'), JStr(Row, 'xml_dps'), JStr(Row, 'request'), True);
      if (JStr(Row, 'status') <> 'autorizada') and JaEmitida(N, Row, Nacional) then
      begin
        R.Strings['status'] := 'sincronizado';
        R.Add('mensagens', TJSONArray.Create);
      end
      else
      begin
        R.Strings['status'] := 'sincronizado';
        R.Add('mensagens', MensagemUnica('info', 'Situação mantida: ' + JStr(Row, 'status')));
      end;
    except
      on E: EApiError do raise;
      on E: Exception do
      begin
        R.Strings['status'] := 'erro';
        R.Add('mensagens', MensagemUnica('erro', E.Message));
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

procedure BuildEmail(const DocId: string; Opts: TJSONObject; out Assunto, Corpo: string;
  out Anexos: TMailAttachments);
var
  Row, Emp: TJSONObject;
  Nome: string;
begin
  Row := GetNFSeRow(DocId);
  try
    Emp := GetEmpresa(JStr(Row, 'cpf_cnpj'));
    try
      Nome := JStr(Emp, 'nome_razao_social');
    finally
      Emp.Free;
    end;
    Assunto := Format('NFS-e nº %s - %s', [JStr(Row, 'numero'), Nome]);
    Corpo := Format('Olá,'#10#10'Segue a Nota Fiscal de Serviço eletrônica nº %s, emitida por %s.'#10 +
      'Código de verificação: %s'#10'%s'#10#10'O XML e o DANFSe estão anexos.'#10,
      [JStr(Row, 'numero'), Nome, JStr(Row, 'codigo_verificacao'), JStr(Row, 'link_url')]);
    SetLength(Anexos, 2);
    Anexos[0].FileName := 'nfse-' + JStr(Row, 'numero') + '.xml';
    Anexos[0].Data := JStr(Row, 'xml_nfse');
    Anexos[1].FileName := 'nfse-' + JStr(Row, 'numero') + '.pdf';
    Anexos[1].Data := DanfsePDF(DocId, JBool(Opts, 'logotipo', True), JStr(Opts, 'mensagem_rodape'));
  finally
    Row.Free;
  end;
end;

procedure HandleEmail(Req: THttpRequest; Res: THttpResponse);
var
  Row: TJSONObject;
begin
  Row := GetNFSeRow(Req.Param('id'));
  try
    if JStr(Row, 'status') <> 'autorizada' then
      raise ApiError(400, 'nfse_nao_autorizada', 'Só NFS-e autorizada pode ser enviada por e-mail.');
    Res.SendJSON(QueueEmail('nfse', JStr(Row, 'id'), JStr(Row, 'cpf_cnpj'), Req.JSON, JStr(Row, 'toma_email'),
      Req.QBool('logotipo', True), Req.Q('mensagem_rodape')));
  finally
    Row.Free;
  end;
end;

procedure RegisterNFSeRoutes;
begin
  LoadCidades;
  RegisterJobKind('nfse.emitir', @JobEmitir, MaxAttempts);
  RegisterJobKind('nfse.cancelar', @JobCancelar, MaxAttempts);
  RegisterEmailBuilder('nfse', @BuildEmail);

  Router.Add('GET', '/nfse', @HandleListar, 'nfse');
  Router.Add('GET', '/nfse/cidades', @HandleCidades, 'nfse');
  Router.Add('GET', '/nfse/cidades/{codigo_ibge}', @HandleCidade, 'nfse');
  Router.Add('POST', '/nfse/dps', @HandleEmitir, 'nfse');
  Router.Add('POST', '/nfse/dps/lotes', @HandleEmitirLote, 'nfse');
  Router.Add('GET', '/nfse/lotes', @HandleListarLotes, 'nfse');
  Router.Add('GET', '/nfse/lotes/{id}', @HandleConsultarLote, 'nfse');
  Router.Add('GET', '/nfse/{id}', @HandleConsultar, 'nfse');
  Router.Add('GET', '/nfse/{id}/cancelamento', @HandleCancelamentoGet, 'nfse');
  Router.Add('POST', '/nfse/{id}/cancelamento', @HandleCancelar, 'nfse');
  Router.Add('POST', '/nfse/{id}/cancelamento/analise-fiscal', @HandleAnaliseFiscal, 'nfse');
  Router.Add('GET', '/nfse/{id}/cancelamento/xml', @HandleCancelamentoXml, 'nfse');
  Router.Add('POST', '/nfse/{id}/email', @HandleEmail, 'nfse');
  Router.Add('GET', '/nfse/{id}/eventos', @HandleEventos, 'nfse');
  Router.Add('GET', '/nfse/{id}/pdf', @HandlePdf, 'nfse');
  Router.Add('POST', '/nfse/{id}/sincronizar', @HandleSincronizar, 'nfse');
  Router.Add('GET', '/nfse/{id}/xml', @HandleXml, 'nfse');
  Router.Add('GET', '/nfse/{id}/xml/dps', @HandleXmlDps, 'nfse');
end;

initialization
  InitCriticalSection(CidadesLock);
finalization
  Cidades.Free;
  CidadeMeta.Free;
  DoneCriticalSection(CidadesLock);
end.
