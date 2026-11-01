unit DFe.Swagger;
{ Swagger UI integration. The OpenAPI document is authored by hand in
  docs/openapi.yaml; this unit only serves the UI shell and the pinned
  swagger-ui-dist assets vendored under vendor/swagger-ui. No third-party
  Pascal middleware is required, and the UI works without internet access. }

{$MODE DELPHI}{$H+}

interface

const
  SWAGGER_UI_VERSION = '5.17.14';

{ True when AName is one of the vendored assets we are willing to serve. }
function SwaggerIsAsset(const AName: string): Boolean;

{ Absolute or relative path of a vendored asset, or '' when missing. }
function SwaggerAssetPath(const AName: string): string;

{ MIME type for a whitelisted asset. }
function SwaggerContentType(const AName: string): string;

{ Swagger UI page that loads ASpecUrl. }
function SwaggerIndexHtml(const ASpecUrl: string): string;

{ Reads a file as raw bytes (used for the JS/CSS/PNG assets). }
function ReadRawFile(const AFileName: string): string;

implementation

uses
  SysUtils, Classes;

const
  ASSETS: array[0..4] of string = (
    'swagger-ui.css',
    'swagger-ui-bundle.js',
    'favicon-16x16.png',
    'favicon-32x32.png',
    'oauth2-redirect.html'
  );

function SwaggerIsAsset(const AName: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := Low(ASSETS) to High(ASSETS) do
    if AName = ASSETS[I] then
    begin
      Result := True;
      Exit;
    end;
end;

function SwaggerAssetPath(const AName: string): string;
var
  Dirs: array[0..4] of string;
  EnvDir, ExeDir: string;
  I: Integer;
begin
  Result := '';
  if not SwaggerIsAsset(AName) then
    Exit;

  ExeDir := IncludeTrailingPathDelimiter(ExtractFilePath(ParamStr(0)));
  EnvDir := Trim(GetEnvironmentVariable('DFE_SWAGGER_DIR'));

  if EnvDir <> '' then
    Dirs[0] := IncludeTrailingPathDelimiter(EnvDir)
  else
    Dirs[0] := 'vendor/swagger-ui/';
  Dirs[1] := ExeDir + 'vendor/swagger-ui/';
  Dirs[2] := ExeDir + '../vendor/swagger-ui/';
  Dirs[3] := ExeDir + '../../vendor/swagger-ui/';
  Dirs[4] := '/app/vendor/swagger-ui/';

  for I := Low(Dirs) to High(Dirs) do
    if (Dirs[I] <> '') and FileExists(Dirs[I] + AName) then
    begin
      Result := Dirs[I] + AName;
      Exit;
    end;
end;

function SwaggerContentType(const AName: string): string;
begin
  if AName = 'swagger-ui.css' then
    Result := 'text/css; charset=utf-8'
  else if AName = 'swagger-ui-bundle.js' then
    Result := 'application/javascript; charset=utf-8'
  else if (AName = 'favicon-16x16.png') or (AName = 'favicon-32x32.png') then
    Result := 'image/png'
  else if AName = 'oauth2-redirect.html' then
    Result := 'text/html; charset=utf-8'
  else
    Result := 'application/octet-stream';
end;

function ReadRawFile(const AFileName: string): string;
var
  Stream: TFileStream;
begin
  Result := '';
  Stream := TFileStream.Create(AFileName, fmOpenRead or fmShareDenyWrite);
  try
    SetLength(Result, Stream.Size);
    if Stream.Size > 0 then
      Stream.ReadBuffer(Result[1], Stream.Size);
  finally
    Stream.Free;
  end;
end;

function SwaggerIndexHtml(const ASpecUrl: string): string;
var
  H: TStringList;
begin
  H := TStringList.Create;
  try
    H.Add('<!DOCTYPE html>');
    H.Add('<html lang="en">');
    H.Add('<head>');
    H.Add('  <meta charset="utf-8">');
    H.Add('  <meta name="viewport" content="width=device-width, initial-scale=1">');
    H.Add('  <meta name="description" content="dfe-api - Brazilian NF-e and NFS-e REST API">');
    H.Add('  <title>dfe-api - API reference</title>');
    H.Add('  <link rel="stylesheet" href="/docs/swagger-ui.css">');
    H.Add('  <link rel="icon" type="image/png" href="/docs/favicon-32x32.png">');
    H.Add('  <style>');
    H.Add('    html { box-sizing: border-box; overflow-y: scroll; }');
    H.Add('    *, *:before, *:after { box-sizing: inherit; }');
    H.Add('    body { margin: 0; background: #fafafa; }');
    H.Add('    .dfe-header { display: flex; align-items: center; gap: 16px;');
    H.Add('      padding: 12px 24px; background: #1b1b1b; color: #f5f5f5;');
    H.Add('      font: 14px/1.4 -apple-system, BlinkMacSystemFont, "Segoe UI",');
    H.Add('      Roboto, Helvetica, Arial, sans-serif; }');
    H.Add('    .dfe-header strong { font-size: 16px; letter-spacing: .3px; }');
    H.Add('    .dfe-header .spacer { margin-left: auto; }');
    H.Add('    .dfe-header a { color: #8ab4f8; text-decoration: none; }');
    H.Add('    .dfe-header a:hover { text-decoration: underline; }');
    H.Add('    .dfe-version { color: #b0b0b0; }');
    H.Add('    .swagger-ui .topbar { display: none; }');
    H.Add('  </style>');
    H.Add('</head>');
    H.Add('<body>');
    H.Add('<header class="dfe-header">');
    H.Add('  <strong>dfe-api</strong>');
    H.Add('  <span>Brazilian NF-e and NFS-e REST API</span>');
    H.Add('  <span class="dfe-version">Swagger UI ' + SWAGGER_UI_VERSION + '</span>');
    H.Add('  <span class="spacer"></span>');
    H.Add('  <a href="' + ASpecUrl + '">OpenAPI 3.0 document</a>');
    H.Add('  <a href="/health">Health</a>');
    H.Add('</header>');
    H.Add('<div id="swagger-ui"></div>');
    H.Add('<script src="/docs/swagger-ui-bundle.js"></script>');
    H.Add('<script>');
    H.Add('  window.ui = SwaggerUIBundle({');
    H.Add('    url: "' + ASpecUrl + '",');
    H.Add('    dom_id: "#swagger-ui",');
    H.Add('    deepLinking: true,');
    H.Add('    persistAuthorization: true,');
    H.Add('    displayRequestDuration: true,');
    H.Add('    docExpansion: "list",');
    H.Add('    defaultModelsExpandDepth: 1,');
    H.Add('    filter: true,');
    H.Add('    validatorUrl: null,');
    H.Add('    withCredentials: false,');
    H.Add('    presets: [SwaggerUIBundle.presets.apis],');
    H.Add('    layout: "BaseLayout"');
    H.Add('  });');
    H.Add('</script>');
    H.Add('</body>');
    H.Add('</html>');
    Result := H.Text;
  finally
    H.Free;
  end;
end;

end.
