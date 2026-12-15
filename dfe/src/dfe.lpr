{ dfe — API de documentos fiscais (NF-e e NFS-e) com os componentes do ACBr,
  compatível com os endpoints da ACBr API v3 (https://dev.acbr.api.br/docs).

  Uso:
    dfe serve                         inicia a API (padrão)
    dfe migrate                       aplica as migrações do SQLite e sai
    dfe client add <id> [escopos]     cria (ou recria) um cliente OAuth e mostra o segredo
    dfe client secret <id>            gera um novo segredo para o cliente
    dfe client list                   lista os clientes
    dfe client remove <id>            remove o cliente e os tokens dele
    dfe version }
program dfe;

{$mode objfpc}{$H+}

uses
  {$ifdef unix}cthreads, cmem,{$endif}
  Classes, SysUtils, BaseUnix, fpjson,
  DFe.Utils, DFe.Config, DFe.Log, DFe.Db, DFe.Http, DFe.Auth, DFe.Api,
  DFe.Jobs, DFe.Empresas, DFe.ACBr, DFe.NFe, DFe.NFSe, DFe.Boletos, DFe.Docs;

const
  Version = '1.0.0';

var
  Server: THttpServer = nil;
  StopRequested: Boolean = False;

procedure OnSignal(Sig: cint); cdecl;
begin
  StopRequested := True;
end;

procedure OpenDatabase;
begin
  if not DirectoryExists(Config.DataDir) then
    ForceDirectories(Config.DataDir);
  Db := TDb.Create(Config.DbPath);
  Db.Migrate;
end;

procedure RunServe;
var
  Act: SigActionRec;
begin
  if Config.SecretKey = '' then
    raise Exception.Create('DFE_SECRET_KEY é obrigatória (ex.: openssl rand -hex 32).');
  SetSealKey(Config.SecretKey);
  OpenDatabase;
  BootstrapClient;
  if Db.QueryInt('SELECT count(*) FROM clients WHERE active = 1', []) = 0 then
    LogWarn('nenhum cliente OAuth: crie um com "dfe client add <id>" ou DFE_CLIENT_ID/DFE_CLIENT_SECRET', []);

  InitACBr;
  RegisterBaseRoutes;
  RegisterEmpresaRoutes;
  RegisterNFeRoutes;
  RegisterNFSeRoutes;
  RegisterBoletoRoutes;
  if Config.Docs then
    RegisterDocsRoutes(Version);

  Server := THttpServer.Create(@Dispatch, Config.HttpThreads, Config.HttpTimeoutMs, Config.MaxBodyBytes);
  if Config.HttpPort > 0 then
    Server.ListenPlain(Config.HttpBind, Config.HttpPort);
  if Config.HttpsPort > 0 then
  begin
    if (Config.TlsCert = '') or (Config.TlsKey = '') then
      raise Exception.Create('DFE_HTTPS_PORT exige DFE_TLS_CERT e DFE_TLS_KEY.');
    Server.ListenTLS(Config.HttpsBind, Config.HttpsPort, Config.TlsCert, Config.TlsKey,
      Config.AopEnabled, Config.AopCA);
  end
  else if Config.AopEnabled then
    raise Exception.Create('DFE_AOP=true exige o HTTPS (DFE_HTTPS_PORT).');
  if (Config.HttpPort <= 0) and (Config.HttpsPort <= 0) then
    raise Exception.Create('Nenhuma porta configurada (DFE_HTTP_PORT, DFE_HTTPS_PORT).');
  Server.Start;
  StartWorkers(Config.Workers);

  FillChar(Act, SizeOf(Act), 0);
  Act.sa_handler := SigActionHandler(@OnSignal);
  FpSigAction(SIGTERM, @Act, nil);
  FpSigAction(SIGINT, @Act, nil);

  LogInfo('dfe iniciado', ['version', Version, 'workers', Config.Workers, 'db', Config.DbPath,
    'allowed_ips', Config.AllowedIPs.CommaText, 'allowed_clients', Config.AllowedClientIds.CommaText]);
  while not StopRequested do
    Sleep(250);
  LogInfo('encerrando', []);
  Server.Stop;
  StopWorkers;
  FreeAndNil(Server);
end;

procedure RunClient;
var
  Cmd, Id, Scopes, Secret: string;
  L: TJSONArray;
  I: Integer;
begin
  OpenDatabase;
  Cmd := ParamStr(2);
  Id := ParamStr(3);
  if Cmd = 'add' then
  begin
    Scopes := ParamStr(4);
    if Scopes = '' then Scopes := AllScopes;
    Secret := CreateClient(Id, 'cli', Scopes);
    WriteLn('client_id=', Id);
    WriteLn('client_secret=', Secret);
    WriteLn('scope=', Scopes);
  end
  else if Cmd = 'secret' then
  begin
    Secret := RandomToken(32);
    SetClientSecret(Id, Secret);
    WriteLn('client_id=', Id);
    WriteLn('client_secret=', Secret);
  end
  else if Cmd = 'remove' then
  begin
    DeleteClient(Id);
    WriteLn('removido: ', Id);
  end
  else if Cmd = 'list' then
  begin
    L := ListClients;
    try
      for I := 0 to L.Count - 1 do
        WriteLn(L.Objects[I].AsJSON);
    finally
      L.Free;
    end;
  end
  else
    raise Exception.Create('Uso: dfe client add|secret|list|remove <client_id> [escopos]');
end;

var
  Cmd: string;
  I: Integer;
begin
  MaskFPUExceptions;
  // Datas como no Brasil: o ACBr imprime boletos e DANFEs com o formato do sistema
  DefaultFormatSettings.ShortDateFormat := 'dd/mm/yyyy';
  DefaultFormatSettings.DateSeparator := '/';
  DefaultFormatSettings.LongTimeFormat := 'hh:nn:ss';
  DefaultFormatSettings.TimeSeparator := ':';
  Config.Load;
  SetLogLevel(Config.LogLevel);
  Cmd := LowerCase(ParamStr(1));
  if Cmd = '' then Cmd := 'serve';
  try
    if Cmd = 'serve' then
      RunServe
    else if Cmd = 'migrate' then
    begin
      OpenDatabase;
      WriteLn('ok');
    end
    else if Cmd = 'client' then
      RunClient
    else if (Cmd = 'openapi') or (Cmd = 'routes') then
    begin
      // sem subir o servidor: o documento de /openapi/v1.json, ou as rotas ("GET /nfe")
      LogToStdErr;
      RegisterBaseRoutes;
      RegisterEmpresaRoutes;
      RegisterNFeRoutes;
      RegisterNFSeRoutes;
      RegisterBoletoRoutes;
      RegisterDocsRoutes(Version);
      if Cmd = 'openapi' then
        WriteLn(OpenAPIDocument)
      else
        for I := 0 to Router.Count - 1 do
          WriteLn(Router.Item(I).Method, ' ', Router.Item(I).Pattern);
    end
    else if (Cmd = 'version') or (Cmd = '--version') then
      WriteLn('dfe ', Version)
    else
    begin
      WriteLn('Uso: dfe [serve|migrate|client|openapi|routes|version]');
      ExitCode := 2;
    end;
  except
    on E: Exception do
    begin
      LogError('falha fatal', ['error', E.Message]);
      ExitCode := 1;
    end;
  end;
  FreeAndNil(Db);
end.
