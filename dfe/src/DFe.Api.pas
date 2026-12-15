{ Despacho das requisições: request id, IP do cliente, allowlists, OAuth,
  escopos, erros no formato da ACBr API e o log de acesso. }
unit DFe.Api;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, DFe.Http;

var
  Router: TRouter;

procedure Dispatch(Req: THttpRequest; Res: THttpResponse);

{ Paginação OData-like da ACBr API: $top, $skip, $inlinecount }
type
  TPage = record
    Top, Skip: Integer;
    InlineCount: Boolean;
  end;

function ReadPage(Req: THttpRequest): TPage;
{ {"@count": n, "data": [...]} — Items passa a pertencer ao resultado }
function Listing(Items: TJSONArray; const Page: TPage; Total: Int64): TJSONObject;

procedure RegisterBaseRoutes;

implementation

uses
  DFe.Utils, DFe.Config, DFe.Auth, DFe.Log, DFe.Db;

function ReadPage(Req: THttpRequest): TPage;
begin
  Result.Top := Req.QInt('$top', Req.QInt('top', 10));
  if Result.Top < 1 then Result.Top := 10;
  if Result.Top > 100 then Result.Top := 100;
  Result.Skip := Req.QInt('$skip', Req.QInt('skip', 0));
  if Result.Skip < 0 then Result.Skip := 0;
  Result.InlineCount := Req.QBool('$inlinecount', Req.QBool('inlinecount', False));
end;

function Listing(Items: TJSONArray; const Page: TPage; Total: Int64): TJSONObject;
begin
  Result := TJSONObject.Create;
  if Page.InlineCount then
    Result.Int64s['@count'] := Total;
  Result.Add('data', Items);
end;

function ResolveClientIP(Req: THttpRequest): string;
var
  CF, XFF: string;
  P: Integer;
  Trusted: Boolean;
begin
  Result := Req.RemoteIP;
  // Só confia nos cabeçalhos da Cloudflare quando a conexão provou vir dela
  // (certificado do AOP verificado) ou veio de um proxy declarado.
  Trusted := (Config.TrustProxyHeaders and Req.IsTLS and Req.PeerVerified) or
    ((Config.TrustedProxies.Count > 0) and IPAllowed(Req.RemoteIP, Config.TrustedProxies));
  if not Trusted then Exit;
  CF := Req.Header('cf-connecting-ip');
  if CF <> '' then
    Exit(CF);
  XFF := Req.Header('x-forwarded-for');
  if XFF <> '' then
  begin
    P := Pos(',', XFF);
    if P > 0 then
      XFF := Copy(XFF, 1, P - 1);
    Result := Trim(XFF);
  end;
end;

procedure Dispatch(Req: THttpRequest; Res: THttpResponse);
var
  Route: TRoute;
  M: Integer;
  E2: EApiError;
begin
  Req.RequestId := Req.Header('x-request-id');
  if Req.RequestId = '' then
    Req.RequestId := Req.Header('cf-ray');
  if Req.RequestId = '' then
    Req.RequestId := NewId('req');
  Req.ClientIP := ResolveClientIP(Req);
  try
    try
      M := Router.Match(Req, Route);
      if M = 404 then
        raise ApiError(404, 'not_found', 'Rota não encontrada: ' + Req.Method + ' ' + Req.Path);
      if M = 405 then
        raise ApiError(405, 'method_not_allowed', 'Método não permitido: ' + Req.Method + ' ' + Req.Path);

      if not Route.Public_ then
      begin
        if (Config.AllowedIPs.Count > 0) and not IPAllowed(Req.ClientIP, Config.AllowedIPs) then
        begin
          LogWarn('IP recusado', ['ip', Req.ClientIP, 'path', Req.Path]);
          raise ApiError(403, 'forbidden', 'Origem não autorizada.');
        end;
        if not Authenticate(Req, Res) then Exit;
        if not HasScope(Req.Scopes, Route.Scope) then
          raise ApiError(403, 'insufficient_scope', 'O token não tem o escopo "' + Route.Scope + '".');
      end
      else if (Route.Scope = 'token') and (Config.AllowedIPs.Count > 0) and
        not IPAllowed(Req.ClientIP, Config.AllowedIPs) then
        raise ApiError(403, 'forbidden', 'Origem não autorizada.');

      Route.Handler(Req, Res);
    except
      on E: EApiError do
        Res.SendError(E.Status, E.Code, E.Message, E.Details);
      on E: EDbError do
      begin
        LogError('erro de banco', ['path', Req.Path, 'error', E.Message, 'request_id', Req.RequestId]);
        Res.SendError(500, 'internal_error', 'Erro interno ao acessar o banco de dados.');
      end;
      on E: Exception do
      begin
        LogError('erro', ['path', Req.Path, 'error', E.Message, 'class', E.ClassName, 'request_id', Req.RequestId]);
        E2 := ApiError(500, 'internal_error', E.Message);
        try
          Res.SendError(E2.Status, E2.Code, E2.Message);
        finally
          E2.Free;
        end;
      end;
    end;
  finally
    if Req.Path <> '/health' then
      LogInfo('http', ['method', Req.Method, 'path', Req.Path, 'status', Res.Status,
        'ms', Integer(GetTickCount64 - Req.StartedAt), 'ip', Req.ClientIP, 'client_id', Req.ClientId,
        'request_id', Req.RequestId]);
  end;
end;

procedure HandleHealth(Req: THttpRequest; Res: THttpResponse);
begin
  Db.QueryValue('SELECT 1', []);
  Res.SendJSON(TJSONObject.Create(['status', 'ok', 'time', NowISO]));
end;

procedure HandleRoot(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendJSON(TJSONObject.Create(['name', 'dfe', 'description',
    'API de documentos fiscais (NF-e e NFS-e) com o ACBr, compatível com a ACBr API v3',
    'token_url', '/realms/ACBrAPI/protocol/openid-connect/token']));
end;

procedure RegisterBaseRoutes;
begin
  Router.Add('GET', '/', @HandleRoot, '', True);
  Router.Add('GET', '/health', @HandleHealth, '', True);
  Router.Add('POST', '/realms/ACBrAPI/protocol/openid-connect/token', @HandleToken, 'token', True);
  Router.Add('POST', '/oauth/token', @HandleToken, 'token', True);
end;

initialization
  Router := TRouter.Create;

finalization
  Router.Free;
end.
