unit DFe.Docs;

{ O documento OpenAPI (/openapi/v1.json) e a página do Scalar que o lê (/docs).
  O Scalar e as fontes dele vêm embutidos no binário (scripts/fetch-scalar.sh baixa do
  npm e o build.sh embute) e são servidos em /docs/scalar-<versão>.js e /docs/fonts/: a
  página não busca nada fora do dfe.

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
  SysUtils, Classes, fpjson, jsonparser, zstream,
  DFe.Http, DFe.Api, DFe.Log;

{$I openapi_acbr.inc}
{$I openapi_dfe.inc}
{$I scalar_version.inc} // a mesma da API em Go (api/internal/docs)
{$I scalar_js.inc}      // ScalarJsGz: dist/browser/standalone.js em gzip
{$I scalar_fonts.inc}   // ScalarFonts: Inter e JetBrains Mono (woff2) e as licenças

const
  ScalarPath = '/docs/scalar-' + ScalarVersion + '.js';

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
    '<script src="' + ScalarPath + '"></script>'#10 +
    '</body>'#10 +
    '</html>'#10;

  Methods: array[0..4] of string = ('get', 'post', 'put', 'delete', 'patch');

var
  Document: RawByteString;
  ScalarGz, ScalarJs: RawByteString;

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
      if ((Length(R.Pattern) > 1) and (R.Pattern[Length(R.Pattern)] = '/'))
        or (Copy(R.Pattern, 1, 6) = '/docs/') then
        Continue; // apelido com barra no fim (/docs/) e os arquivos da página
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

{ Descomprime um gzip de um membro só (o que o gzip -n gera) }
function Gunzip(const Gz: RawByteString): RawByteString;
var
  Flg: Byte;
  P, N: Integer;
  Src: TStringStream;
  Z: TDecompressionStream;
begin
  if (Length(Gz) < 18) or (Gz[1] <> #$1F) or (Gz[2] <> #$8B) or (Gz[3] <> #8) then
    raise Exception.Create('scalar: gzip inválido');
  Flg := Ord(Gz[4]);
  P := 11; // depois do cabeçalho fixo
  if Flg and 4 <> 0 then P := P + 2 + Ord(Gz[P]) + Ord(Gz[P + 1]) shl 8; // FEXTRA
  if Flg and 8 <> 0 then begin while Gz[P] <> #0 do Inc(P); Inc(P); end; // FNAME
  if Flg and 16 <> 0 then begin while Gz[P] <> #0 do Inc(P); Inc(P); end; // FCOMMENT
  if Flg and 2 <> 0 then Inc(P, 2); // FHCRC
  // ISIZE: o tamanho original, nos 4 últimos bytes
  N := Ord(Gz[Length(Gz) - 3]) or Ord(Gz[Length(Gz) - 2]) shl 8 or
    Ord(Gz[Length(Gz) - 1]) shl 16 or Ord(Gz[Length(Gz)]) shl 24;
  Result := '';
  SetLength(Result, N);
  Src := TStringStream.Create(Copy(Gz, P, Length(Gz) - P + 1 - 8));
  try
    Z := TDecompressionStream.Create(Src, True); // deflate cru, sem cabeçalho zlib
    try
      if N > 0 then Z.ReadBuffer(Result[1], N);
    finally
      Z.Free;
    end;
  finally
    Src.Free;
  end;
end;

procedure HandleScalar(Req: THttpRequest; Res: THttpResponse);
begin
  // o nome muda com a versão: pode ficar em cache para sempre
  Res.Headers.Add('Cache-Control: public, max-age=31536000, immutable');
  Res.Headers.Add('Vary: Accept-Encoding');
  if Pos('gzip', LowerCase(Req.Header('Accept-Encoding'))) > 0 then
  begin
    Res.Headers.Add('Content-Encoding: gzip');
    Res.SendText(ScalarGz, 'text/javascript; charset=utf-8');
  end
  else
    Res.SendText(ScalarJs, 'text/javascript; charset=utf-8');
end;

procedure HandleFont(Req: THttpRequest; Res: THttpResponse);
var
  I: Integer;
  Name: string;
  Data: RawByteString;
begin
  Name := Req.Param('arquivo');
  for I := Low(ScalarFonts) to High(ScalarFonts) do
    if ScalarFonts[I].Name = Name then
    begin
      Data := '';
      SetLength(Data, ScalarFonts[I].Size);
      Move(ScalarFonts[I].Data^, Data[1], ScalarFonts[I].Size);
      Res.Headers.Add('Cache-Control: public, max-age=604800');
      if ExtractFileExt(Name) = '.woff2' then
        Res.SendText(Data, 'font/woff2')
      else
        Res.SendText(Data, 'text/plain; charset=utf-8');
      Exit;
    end;
  Res.SendError(404, 'nao_encontrado', 'Arquivo não encontrado.');
end;

procedure RegisterDocsRoutes(const Version: string);
begin
  ScalarGz := BytesToString(ScalarJsGz);
  ScalarJs := Gunzip(ScalarGz);
  Router.Add('GET', '/openapi/v1.json', @HandleOpenAPI, '', True);
  Router.Add('GET', '/docs', @HandleDocs, '', True);
  Router.Add('GET', '/docs/', @HandleDocs, '', True);
  Router.Add('GET', ScalarPath, @HandleScalar, '', True);
  Router.Add('GET', '/docs/fonts/{arquivo}', @HandleFont, '', True);
  Document := BuildOpenAPI(Version);
end;

end.
