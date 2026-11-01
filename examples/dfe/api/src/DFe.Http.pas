unit DFe.Http;
{ HTTP layer: middleware (request id, CORS, API key auth, error mapping) and the
  REST controllers. Handlers stay thin; all business rules live in DFe.Services. }

{$MODE DELPHI}{$H+}

interface

uses
  DFe.Config, DFe.Services;

procedure RegisterRoutes(const AConfig: TDFeConfig; const AServices: TDFeServices);

implementation

uses
  SysUtils, Classes, StrUtils, fpjson,
  Horse, Horse.Commons,
  DFe.Types, DFe.Log, DFe.Storage, DFe.Swagger;

const
  CONTENT_JSON = 'application/json; charset=utf-8';
  CONTENT_XML  = 'application/xml; charset=utf-8';

var
  GConfig: TDFeConfig;
  GServices: TDFeServices;

{ ------------------------------------------------------------------ plumbing }

function RequestPath(Req: THorseRequest): string;
begin
  Result := Req.RawWebRequest.PathInfo;
  if Result = '' then
    Result := '/';
end;

function RequestMethod(Req: THorseRequest): string;
begin
  Result := UpperCase(Req.RawWebRequest.Method);
end;

procedure RequireBodySize(const ABody: string);
begin
  if Length(ABody) > GConfig.MaxBodyBytes then
    raise EDFeError.Create(413, 'payload_too_large',
      Format('Request body exceeds the %d byte limit', [GConfig.MaxBodyBytes]));
end;

function RequireIdempotencyKey(Req: THorseRequest): string;
begin
  Result := Trim(Req.Headers['Idempotency-Key']);
  if Length(Result) > 128 then
    raise BadRequest('Idempotency-Key must have at most 128 characters',
      DetailField('Idempotency-Key', 'maxLength=128'));
end;

function OriginAllowed(const AOrigin: string): Boolean;
var
  Parts: TStringList;
  I: Integer;
begin
  Result := False;
  if GConfig.CorsOrigins = '*' then
    Exit(True);
  Parts := TStringList.Create;
  try
    Parts.Delimiter := ',';
    Parts.StrictDelimiter := True;
    Parts.DelimitedText := GConfig.CorsOrigins;
    for I := 0 to Parts.Count - 1 do
      if SameText(Trim(Parts[I]), AOrigin) then
      begin
        Result := True;
        Exit;
      end;
  finally
    Parts.Free;
  end;
end;

function ReadTextFile(const APath: string): string;
var
  S: TStringList;
begin
  S := TStringList.Create;
  try
    S.LoadFromFile(APath);
    Result := S.Text;
  finally
    S.Free;
  end;
end;

function FindOpenApiFile: string;
var
  Candidates: array[0..4] of string;
  ExeDir, Override: string;
  I: Integer;
begin
  Result := '';
  ExeDir := IncludeTrailingPathDelimiter(ExtractFilePath(ParamStr(0)));
  Override := Trim(GetEnvironmentVariable('DFE_OPENAPI_FILE'));
  if Override <> '' then
    Candidates[0] := Override
  else
    Candidates[0] := 'docs/openapi.yaml';
  Candidates[1] := ExeDir + 'docs/openapi.yaml';
  Candidates[2] := ExeDir + '../docs/openapi.yaml';
  Candidates[3] := ExeDir + '../../docs/openapi.yaml';
  Candidates[4] := '/app/docs/openapi.yaml';
  for I := Low(Candidates) to High(Candidates) do
    if (Candidates[I] <> '') and FileExists(Candidates[I]) then
    begin
      Result := Candidates[I];
      Exit;
    end;
end;

procedure SendError(Res: THorseResponse; const AStatus: Integer;
  const ACode, AMessage, ADetails: string);
begin
  Res.Status(AStatus).ContentType(CONTENT_JSON).Send(
    ErrorBody(ACode, AMessage, CurrentRequestId, ADetails));
end;

function DocumentJson(const ADoc: TDocument): TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Add('kind', DFeKindToStr(ADoc.Kind));
  Result.Add('chave', ADoc.Chave);
  Result.Add('numero', ADoc.Numero);
  Result.Add('serie', ADoc.Serie);
  Result.Add('cnpj', ADoc.Cnpj);
  Result.Add('status', DocStatusToStr(ADoc.Status));
  Result.Add('cstat', ADoc.CStat);
  Result.Add('xmotivo', ADoc.XMotivo);
  Result.Add('protocolo', ADoc.Protocolo);
  Result.Add('codigoVerificacao', ADoc.CodigoVerificacao);
  Result.Add('link', ADoc.Link);
  Result.Add('ambiente', ADoc.Ambiente);
  Result.Add('backend', ADoc.Backend);
  Result.Add('requestId', ADoc.RequestId);
  Result.Add('createdAt', ADoc.CreatedAt);
  Result.Add('updatedAt', ADoc.UpdatedAt);
end;

function IssueResultJson(const AKind: string;
  const AResult: TIssueResult): TJSONObject;
begin
  Result := TJSONObject.Create;
  Result.Add('kind', AKind);
  Result.Add('chave', AResult.Chave);
  Result.Add('numero', AResult.Numero);
  Result.Add('serie', AResult.Serie);
  Result.Add('cnpj', AResult.Cnpj);
  Result.Add('status', DocStatusToStr(AResult.Status));
  Result.Add('cstat', AResult.CStat);
  Result.Add('xmotivo', AResult.XMotivo);
  Result.Add('protocolo', AResult.Protocolo);
  Result.Add('codigoVerificacao', AResult.CodigoVerificacao);
  Result.Add('link', AResult.Link);
  Result.Add('ambiente', AResult.Ambiente);
  Result.Add('replayed', AResult.Replayed);
end;

procedure SendIssue(const Res: THorseResponse; const AKind: string;
  const AResult: TIssueResult; const AIsCreate: Boolean);
var
  O, Details: TJSONObject;
  Body: string;
begin
  Res.AddHeader('X-Request-Id', CurrentRequestId);
  if AResult.Replayed then
    Res.AddHeader('Idempotent-Replay', 'true');

  if not AResult.Success then
  begin
    Details := TJSONObject.Create;
    try
      Details.Add('chave', AResult.Chave);
      Details.Add('status', DocStatusToStr(AResult.Status));
      Details.Add('cstat', AResult.CStat);
      Details.Add('xmotivo', AResult.XMotivo);
      SendError(Res, 422, 'document_rejected',
        'The document was rejected by the authority', Details.AsJSON);
    finally
      Details.Free;
    end;
    Exit;
  end;

  O := IssueResultJson(AKind, AResult);
  try
    Body := O.AsJSON;
  finally
    O.Free;
  end;
  if AResult.Chave <> '' then
    Res.AddHeader('Location', '/v1/' + AKind + '/' + AResult.Chave);
  if AIsCreate and (not AResult.Replayed) then
    Res.Status(201)
  else
    Res.Status(200);
  Res.ContentType(CONTENT_JSON).Send(Body);
end;

{ ---------------------------------------------------------------- middleware }

procedure MiddlewareContext(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
var
  Start: QWord;
  Status: Integer;
  Fields: TJSONObject;
begin
  CurrentRequestId := Trim(Req.Headers['X-Request-Id']);
  if CurrentRequestId = '' then
    CurrentRequestId := NewUuid;
  Res.AddHeader('X-Request-Id', CurrentRequestId);
  Start := GetTickCount64;

  try
    try
      Next;
    except
      { Raised by a middleware that already answered the request. Horse needs the
        exception to leave the middleware chain; the provider swallows it. }
      on E: EHorseCallbackInterrupted do
        raise;
      on E: EDFeError do
      begin
        LogWarn('request failed', Format(
          '{"code":"%s","status":%d}', [E.Code, E.Status]));
        SendError(Res, E.Status, E.Code, E.Message, E.Details);
      end;
      on E: Exception do
      begin
        LogException('unhandled request error', E);
        SendError(Res, 500, 'internal_error', 'Unexpected internal error', '');
      end;
    end;
  finally
    Status := Res.Status;
    if Status <= 0 then
      Status := 200;

    { Horse answers unmatched routes and wrong methods with a plain-text body.
      Rewrite those two cases so every response follows the JSON error shape. }
    if (Status = 404) and SameText(Trim(Res.RawWebResponse.Content),
      'Not Found') then
      SendError(Res, 404, 'not_found',
        'No route for ' + RequestMethod(Req) + ' ' + RequestPath(Req), '')
    else if (Status = 405) and SameText(Trim(Res.RawWebResponse.Content),
      'Method Not Allowed') then
      SendError(Res, 405, 'method_not_allowed',
        RequestMethod(Req) + ' is not allowed for ' + RequestPath(Req), '');

    Status := Res.Status;
    Fields := TJSONObject.Create;
    try
      Fields.Add('method', RequestMethod(Req));
      Fields.Add('path', RequestPath(Req));
      Fields.Add('status', Status);
      Fields.Add('duration_ms', Int64(GetTickCount64 - Start));
      LogInfo('request', Fields.AsJSON);
    finally
      Fields.Free;
    end;
  end;
end;

procedure MiddlewareCors(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
var
  Origin: string;
begin
  Origin := Trim(Req.Headers['Origin']);
  if GConfig.CorsOrigins = '*' then
    Res.AddHeader('Access-Control-Allow-Origin', '*')
  else if (Origin <> '') and OriginAllowed(Origin) then
    Res.AddHeader('Access-Control-Allow-Origin', Origin);

  Res.AddHeader('Vary', 'Origin');
  Res.AddHeader('Access-Control-Allow-Headers',
    'Authorization, Content-Type, Idempotency-Key, X-Api-Key, X-Request-Id');
  Res.AddHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
  Res.AddHeader('Access-Control-Max-Age', '600');

  if RequestMethod(Req) = 'OPTIONS' then
  begin
    Res.Status(204).Send('');
    raise EHorseCallbackInterrupted.Create;
  end;
  Next;
end;

procedure MiddlewareAuth(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
var
  Path, Key, Auth: string;
begin
  Path := RequestPath(Req);
  if (Path = '/') or (Path = '/health') or (Path = '/openapi.yaml') or
     (Path = '/docs') or (Path = '/docs/') or
     AnsiStartsText('/docs/', Path) then
  begin
    Next;
    Exit;
  end;

  Key := Trim(Req.Headers['X-Api-Key']);
  if Key = '' then
  begin
    Auth := Trim(Req.Headers['Authorization']);
    if AnsiStartsText('Bearer ', Auth) then
      Key := Trim(Copy(Auth, 8, Length(Auth)));
  end;

  if not GConfig.IsValidApiKey(Key) then
  begin
    SendError(Res, 401, 'unauthorized',
      'A valid API key is required (X-Api-Key or Authorization: Bearer)', '');
    raise EHorseCallbackInterrupted.Create;
  end;
  Next;
end;

{ ----------------------------------------------------------------- handlers }

procedure HRoot(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  O: TJSONObject;
begin
  O := TJSONObject.Create;
  try
    O.Add('service', 'dfe-api');
    O.Add('version', DFE_API_VERSION);
    O.Add('backend', BackendToStr(GConfig.Backend));
    O.Add('environment', IfThen(GConfig.NFeAmbienteProducao, 'producao',
      'homologacao'));
    O.Add('docs', '/docs');
    O.Add('openapi', '/openapi.yaml');
    Res.Status(200).ContentType(CONTENT_JSON).Send(O.AsJSON);
  finally
    O.Free;
  end;
end;

procedure HHealth(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  O: TJSONObject;
  Ok: Boolean;
begin
  Ok := GServices.Ping;
  O := TJSONObject.Create;
  try
    O.Add('status', IfThen(Ok, 'ok', 'degraded'));
    O.Add('backend', BackendToStr(GConfig.Backend));
    O.Add('database', IfThen(Ok, 'ok', 'unavailable'));
    O.Add('version', DFE_API_VERSION);
    O.Add('time', NowIso);
    if Ok then
      Res.Status(200)
    else
      Res.Status(503);
    Res.ContentType(CONTENT_JSON).Send(O.AsJSON);
  finally
    O.Free;
  end;
end;

procedure HOpenApi(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  FileName, Content: string;
begin
  FileName := FindOpenApiFile;
  if FileName = '' then
  begin
    SendError(Res, 404, 'not_found', 'openapi.yaml is not available', '');
    Exit;
  end;
  Content := ReadTextFile(FileName);
  Res.AddHeader('Cache-Control', 'no-cache');
  Res.Status(200).ContentType('application/yaml; charset=utf-8').Send(Content);
end;

procedure HDocsPage(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
begin
  Res.AddHeader('Cache-Control', 'no-cache');
  Res.AddHeader('X-Content-Type-Options', 'nosniff');
  Res.Status(200).ContentType('text/html; charset=utf-8').Send(
    SwaggerIndexHtml('/openapi.yaml'));
end;

procedure HDocsAsset(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
var
  Name, FileName, Content: string;
begin
  Name := Req.Params['asset'];
  if not SwaggerIsAsset(Name) then
  begin
    SendError(Res, 404, 'not_found',
      'Unknown documentation asset: ' + Name, '');
    Exit;
  end;

  FileName := SwaggerAssetPath(Name);
  if FileName = '' then
  begin
    SendError(Res, 404, 'not_found',
      'Swagger UI assets are not installed; see docs/API.md', '');
    Exit;
  end;

  Content := ReadRawFile(FileName);
  Res.AddHeader('Cache-Control', 'public, max-age=86400');
  Res.AddHeader('X-Content-Type-Options', 'nosniff');
  Res.Status(200).ContentType(SwaggerContentType(Name)).Send(Content);
end;

procedure HIssueNFe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Xml: string;
  R: TIssueResult;
begin
  Xml := Req.Body;
  RequireBodySize(Xml);
  R := GServices.IssueNFe(Xml, RequireIdempotencyKey(Req), CurrentRequestId,
    GConfig.NFeSincrono);
  SendIssue(Res, 'nfe', R, True);
end;

procedure HSignNFe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Xml: string;
begin
  Xml := Req.Body;
  RequireBodySize(Xml);
  Res.Status(200).ContentType(CONTENT_XML).Send(GServices.SignNFe(Xml));
end;

procedure HStatusNFe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  S: TServiceStatus;
  O: TJSONObject;
begin
  S := GServices.StatusNFe;
  O := TJSONObject.Create;
  try
    O.Add('online', S.Online);
    O.Add('uf', S.UF);
    O.Add('ambiente', S.Ambiente);
    O.Add('versao', S.Versao);
    O.Add('cstat', S.CStat);
    O.Add('xmotivo', S.XMotivo);
    O.Add('tempo', S.Tempo);
    Res.Status(200).ContentType(CONTENT_JSON).Send(O.AsJSON);
  finally
    O.Free;
  end;
end;

procedure HCancelNFe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Root: TJSONObject;
  Justificativa, Chave: string;
  R: TIssueResult;
begin
  RequireBodySize(Req.Body);
  Root := ParseJsonObject(Req.Body);
  try
    Justificativa := JsonGetStr(Root, 'justificativa',
      JsonGetStr(Root, 'motivo', ''));
  finally
    Root.Free;
  end;

  Chave := Req.Params['chave'];
  R := GServices.CancelNFe(Chave, Justificativa, CurrentRequestId);
  SendIssue(Res, 'nfe', R, False);
end;

procedure HGetNFe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Doc: TDocument;
  O: TJSONObject;
begin
  Doc := GServices.GetDocument(dkNFe, Req.Params['chave']);
  O := DocumentJson(Doc);
  try
    Res.Status(200).ContentType(CONTENT_JSON).Send(O.AsJSON);
  finally
    O.Free;
  end;
end;

procedure HGetNFeXml(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Xml, Version: string;
begin
  Version := Req.Query['version'];
  Xml := GServices.GetXml(dkNFe, Req.Params['chave'], Version);
  Res.AddHeader('Content-Disposition',
    'inline; filename="' + Req.Params['chave'] + '.xml"');
  Res.Status(200).ContentType(CONTENT_XML).Send(Xml);
end;

procedure HGetNFeEvents(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
begin
  Res.Status(200).ContentType(CONTENT_JSON).Send(
    GServices.GetEvents(dkNFe, Req.Params['chave']));
end;

procedure HIssueNFSe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  R: TIssueResult;
begin
  RequireBodySize(Req.Body);
  R := GServices.IssueNFSe(Req.Body, RequireIdempotencyKey(Req),
    CurrentRequestId, GConfig.NFSeSincrono);
  SendIssue(Res, 'nfse', R, True);
end;

procedure HGetNFSe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Doc: TDocument;
  O: TJSONObject;
begin
  Doc := GServices.GetDocument(dkNFSe, Req.Params['numero']);
  O := DocumentJson(Doc);
  try
    Res.Status(200).ContentType(CONTENT_JSON).Send(O.AsJSON);
  finally
    O.Free;
  end;
end;

procedure HGetNFSeXml(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Xml, Version: string;
begin
  Version := Req.Query['version'];
  Xml := GServices.GetXml(dkNFSe, Req.Params['numero'], Version);
  Res.AddHeader('Content-Disposition',
    'inline; filename="nfse-' + Req.Params['numero'] + '.xml"');
  Res.Status(200).ContentType(CONTENT_XML).Send(Xml);
end;

procedure HGetNFSeEvents(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
begin
  Res.Status(200).ContentType(CONTENT_JSON).Send(
    GServices.GetEvents(dkNFSe, Req.Params['numero']));
end;

procedure HCancelNFSe(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Root: TJSONObject;
  Motivo, Codigo: string;
  R: TIssueResult;
begin
  RequireBodySize(Req.Body);
  Root := ParseJsonObject(Req.Body);
  try
    Motivo := JsonGetStr(Root, 'motivo',
      JsonGetStr(Root, 'justificativa', ''));
    Codigo := JsonGetStr(Root, 'codigo',
      JsonGetStr(Root, 'codigoVerificacao', ''));
  finally
    Root.Free;
  end;

  R := GServices.CancelNFSe(Req.Params['numero'], Codigo, Motivo,
    CurrentRequestId);
  SendIssue(Res, 'nfse', R, False);
end;

procedure HListDocuments(Req: THorseRequest; Res: THorseResponse;
  Next: TNextProc);
var
  Kind, Status: string;
  Limit, Offset, I: Integer;
  Docs: TDocumentArray;
  Arr: TJSONArray;
  O: TJSONObject;
begin
  Kind := LowerCase(Trim(Req.Query['kind']));
  if (Kind <> '') and (Kind <> 'nfe') and (Kind <> 'nfse') then
    raise BadRequest('kind must be "nfe" or "nfse"',
      DetailField('kind', 'allowed=nfe,nfse'));

  Status := LowerCase(Trim(Req.Query['status']));
  if (Status <> '') and (Status <> 'processing') and (Status <> 'authorized') and
     (Status <> 'rejected') and (Status <> 'cancelled') and
     (Status <> 'error') then
    raise BadRequest('status is not a valid document status',
      DetailField('status', 'allowed=processing,authorized,rejected,cancelled,error'));

  Limit := StrToIntDef(Req.Query['limit'], 50);
  Offset := StrToIntDef(Req.Query['offset'], 0);
  if (Limit < 1) or (Limit > 200) then
    raise BadRequest('limit must be between 1 and 200',
      DetailField('limit', 'range=1..200'));
  if Offset < 0 then
    raise BadRequest('offset must be zero or positive',
      DetailField('offset', 'min=0'));

  Docs := GServices.ListDocuments(Kind, Status, Limit, Offset);
  Arr := TJSONArray.Create;
  try
    for I := 0 to Length(Docs) - 1 do
      Arr.Add(DocumentJson(Docs[I]));

    O := TJSONObject.Create;
    try
      O.Add('data', Arr);
      Arr := nil;
      O.Add('limit', Limit);
      O.Add('offset', Offset);
      O.Add('count', Length(Docs));
      Res.Status(200).ContentType(CONTENT_JSON).Send(O.AsJSON);
    finally
      O.Free;
    end;
  finally
    Arr.Free;
  end;
end;

procedure HStats(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
var
  Body: string;
begin
  Body := GServices.Stats;
  Res.Status(200).ContentType(CONTENT_JSON).Send(Body);
end;

procedure HNotFound(Req: THorseRequest; Res: THorseResponse; Next: TNextProc);
begin
  if Res.Status >= 400 then
    Exit;
  SendError(Res, 404, 'not_found',
    'No route for ' + RequestMethod(Req) + ' ' + RequestPath(Req), '');
end;

{ ----------------------------------------------------------------- register }

procedure RegisterRoutes(const AConfig: TDFeConfig;
  const AServices: TDFeServices);
begin
  GConfig := AConfig;
  GServices := AServices;

  THorse.Use(MiddlewareContext);
  THorse.Use(MiddlewareCors);
  THorse.Use(MiddlewareAuth);

  THorse.Get('/', HRoot);
  THorse.Get('/health', HHealth);
  THorse.Get('/openapi.yaml', HOpenApi);
  THorse.Get('/docs', HDocsPage);
  THorse.Get('/docs/', HDocsPage);
  THorse.Get('/docs/:asset', HDocsAsset);

  THorse.Get('/v1/nfe/status', HStatusNFe);
  THorse.Post('/v1/nfe', HIssueNFe);
  THorse.Post('/v1/nfe/sign', HSignNFe);
  THorse.Get('/v1/nfe/:chave', HGetNFe);
  THorse.Get('/v1/nfe/:chave/xml', HGetNFeXml);
  THorse.Get('/v1/nfe/:chave/events', HGetNFeEvents);
  THorse.Post('/v1/nfe/:chave/cancel', HCancelNFe);

  THorse.Post('/v1/nfse', HIssueNFSe);
  THorse.Get('/v1/nfse/:numero', HGetNFSe);
  THorse.Get('/v1/nfse/:numero/xml', HGetNFSeXml);
  THorse.Get('/v1/nfse/:numero/events', HGetNFSeEvents);
  THorse.Post('/v1/nfse/:numero/cancel', HCancelNFSe);

  THorse.Get('/v1/documents', HListDocuments);
  THorse.Get('/v1/stats', HStats);

  THorse.All('/*', HNotFound);
end;

end.
