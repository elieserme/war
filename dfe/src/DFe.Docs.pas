unit DFe.Docs;

{ O documento OpenAPI (/openapi/v1.json) e a página do Scalar que o lê (/docs).

  O documento junta, ao subir, dois arquivos embutidos no binário:
  - docs/acbr.json: as operações da ACBr API que o dfe replica, com os schemas delas
    (gerado por scripts/openapi-acbr.py a partir do documento público da ACBr API);
  - docs/dfe.json: escrito à mão: info, autenticação, as rotas só do dfe (boletos, token,
    health) e o que muda em relação à ACBr API. Vale sobre o acbr.json.
  Depois confere com as rotas registradas: a segurança de cada operação sai do escopo da
  rota, o que o documento tem e o servidor não serve sai, e rota servida sem documentação
  entra com "x-dfe-sem-documentacao" (o smoke test falha se houver alguma). }

{$mode objfpc}{$H+}

interface

{ Registra /openapi/v1.json e /docs. Chamar depois de todas as outras rotas. }
procedure RegisterDocsRoutes(const Version: string);
{ O documento das rotas registradas até aqui }
function BuildOpenAPI(const Version: string): string;
{ O documento montado por RegisterDocsRoutes (o comando "dfe openapi" imprime) }
function OpenAPIDocument: string;

implementation

uses
  SysUtils, Classes, fpjson, jsonparser,
  DFe.Http, DFe.Api, DFe.Log;

{$I openapi_acbr.inc}
{$I openapi_dfe.inc}

const
  ScalarVersion = '1.25.130'; // a mesma da API em Go (api/internal/docs)

  DocsPage =
    '<!doctype html>'#10 +
    '<html lang="pt-BR">'#10 +
    '<head>'#10 +
    '<title>dfe API</title>'#10 +
    '<meta charset="utf-8" />'#10 +
    '<meta name="viewport" content="width=device-width, initial-scale=1" />'#10 +
    '</head>'#10 +
    '<body>'#10 +
    '<script id="api-reference" data-url="/openapi/v1.json"></script>'#10 +
    '<script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference@' + ScalarVersion + '"></script>'#10 +
    '</body>'#10 +
    '</html>'#10;

  Methods: array[0..4] of string = ('get', 'post', 'put', 'delete', 'patch');

var
  Document: RawByteString;

function BytesToString(const B: array of Byte): string;
begin
  SetLength(Result, Length(B));
  if Length(B) > 0 then
    Move(B[0], Result[1], Length(B));
end;

{ B sobre A: objetos se juntam, o resto (listas incluídas) é substituído }
procedure Merge(A, B: TJSONObject);
var
  I, J: Integer;
  K: string;
begin
  for I := 0 to B.Count - 1 do
  begin
    K := B.Names[I];
    J := A.IndexOfName(K);
    if (J >= 0) and (A.Items[J] is TJSONObject) and (B.Items[I] is TJSONObject) then
      Merge(TJSONObject(A.Items[J]), TJSONObject(B.Items[I]))
    else
    begin
      if J >= 0 then A.Delete(J);
      A.Add(K, B.Items[I].Clone);
    end;
  end;
end;

function Obj(Parent: TJSONObject; const Name: string): TJSONObject;
var
  I: Integer;
begin
  I := Parent.IndexOfName(Name);
  if (I >= 0) and (Parent.Items[I] is TJSONObject) then
    Exit(TJSONObject(Parent.Items[I]));
  if I >= 0 then Parent.Delete(I);
  Result := TJSONObject.Create;
  Parent.Add(Name, Result);
end;

function IsMethod(const K: string): Boolean;
var
  M: string;
begin
  for M in Methods do
    if K = M then Exit(True);
  Result := False;
end;

function Served(const Path, Method: string): Boolean;
var
  I: Integer;
  R: TRoute;
begin
  for I := 0 to Router.Count - 1 do
  begin
    R := Router.Item(I);
    if (R.Pattern = Path) and (LowerCase(R.Method) = Method) then Exit(True);
  end;
  Result := False;
end;

function BuildOpenAPI(const Version: string): string;
var
  Doc, Over, Paths, Item, Op, Resp, Err: TJSONObject;
  Sec: TJSONArray;
  I, J: Integer;
  R: TRoute;
  M, P: string;
  Sem, Fora: TStringList;
begin
  Doc := GetJSON(BytesToString(OpenAPIAcbr)) as TJSONObject;
  Sem := TStringList.Create;
  Fora := TStringList.Create;
  try
    Over := GetJSON(BytesToString(OpenAPIDfe)) as TJSONObject;
    try
      Merge(Doc, Over);
    finally
      Over.Free;
    end;
    if Doc.IndexOfName('x-origem') >= 0 then Doc.Delete('x-origem');
    Obj(Doc, 'info').Strings['version'] := Version;
    Paths := Obj(Doc, 'paths');

    // o que o documento tem e o servidor não serve sai
    for I := Paths.Count - 1 downto 0 do
    begin
      P := Paths.Names[I];
      Item := Paths.Items[I] as TJSONObject;
      for J := Item.Count - 1 downto 0 do
        if IsMethod(Item.Names[J]) and not Served(P, Item.Names[J]) then
        begin
          Fora.Add(UpperCase(Item.Names[J]) + ' ' + P);
          Item.Delete(J);
        end;
      J := 0;
      while (J < Item.Count) and not IsMethod(Item.Names[J]) do Inc(J);
      if J >= Item.Count then Paths.Delete(I);
    end;

    // cada rota servida: documentada, com a segurança do seu escopo e o erro padrão
    for I := 0 to Router.Count - 1 do
    begin
      R := Router.Item(I);
      if (Length(R.Pattern) > 1) and (R.Pattern[Length(R.Pattern)] = '/') then
        Continue; // apelido com barra no fim (/docs/)
      M := LowerCase(R.Method);
      Item := Obj(Paths, R.Pattern);
      if Item.IndexOfName(M) < 0 then
      begin
        Sem.Add(R.Method + ' ' + R.Pattern);
        Op := TJSONObject.Create(['summary', R.Method + ' ' + R.Pattern, 'x-dfe-sem-documentacao', True]);
        Item.Add(M, Op);
      end
      else
        Op := Item.Objects[M];
      if Op.IndexOfName('security') >= 0 then Op.Delete('security');
      Sec := TJSONArray.Create;
      if not R.Public_ then
        Sec.Add(TJSONObject.Create(['oauth2', TJSONArray.Create([R.Scope])]));
      Op.Add('security', Sec);
      Resp := Obj(Op, 'responses');
      if Resp.IndexOfName('default') < 0 then
      begin
        Err := TJSONObject.Create(['description', 'Erro',
          'content', TJSONObject.Create(['application/json', TJSONObject.Create(['schema',
            TJSONObject.Create(['$ref', '#/components/schemas/Erro'])])])]);
        Resp.Add('default', Err);
      end;
    end;

    if Sem.Count > 0 then
      LogWarn('rotas sem documentação OpenAPI (docs/dfe.json)', ['rotas', Sem.CommaText]);
    if Fora.Count > 0 then
      LogWarn('operações documentadas que o dfe não serve (removidas do documento)', ['rotas', Fora.CommaText]);
    Result := Doc.FormatJSON([foSingleLineArray, foSingleLineObject, foSkipWhiteSpace]);
  finally
    Sem.Free;
    Fora.Free;
    Doc.Free;
  end;
end;

function OpenAPIDocument: string;
begin
  Result := Document;
end;

procedure HandleOpenAPI(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(Document, 'application/json; charset=utf-8');
end;

procedure HandleDocs(Req: THttpRequest; Res: THttpResponse);
begin
  Res.SendText(DocsPage, 'text/html; charset=utf-8');
end;

procedure RegisterDocsRoutes(const Version: string);
begin
  Router.Add('GET', '/openapi/v1.json', @HandleOpenAPI, '', True);
  Router.Add('GET', '/docs', @HandleDocs, '', True);
  Router.Add('GET', '/docs/', @HandleDocs, '', True);
  Document := BuildOpenAPI(Version);
end;

end.
