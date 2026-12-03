{ The automatic update (docs/12 §11): the app reads the manifest of the latest release on GitHub
  (latest.json and its two signatures, in the public repository decisao/atende-windows), trusts it
  only when signed by both keys of the publisher built in here (Ed25519 in latest.json.sig and the
  post-quantum ML-DSA-65 in latest.json.mldsa.sig: a missing or wrong one is refused, never
  skipped; the apps before ML-DSA still read only the first), and when the version is newer
  downloads the installer, checks its size and SHA-256 and runs it silently. The installer is per
  user (no administrator), closes the app, replaces it and opens it again; the data of the app
  (the database, the queue, the config) is in another folder and stays. A release made by
  tools/release.mjs. }
unit uUpdate;

{$mode objfpc}{$H+}

interface

uses
  SysUtils;

const
  AppVersion = {$I version.inc};
  DefaultFeed = 'https://github.com/decisao/atende-windows/releases/latest/download/latest.json';
  { The public Ed25519 key of the releases (node tools/release.mjs pubkey). }
  PublisherKey = 'BNdJWbRwvzXlAF+00EMi1ujY5ycFVgbksNWCPjycu8w=';
  { The public ML-DSA-65 key of the releases, the raw 1952 bytes in base64, written here by
    node tools/release.mjs keygen-mldsa. Empty, the app takes no update (and build refuses). }
  PublisherMLDSAKey = '';
  { The suffixes of the signatures, after the address of the manifest. }
  SignatureSuffix = '.sig';
  MLDSASignatureSuffix = '.mldsa.sig';
  { How often the app looks for a new version while open. }
  CheckInterval = 6 * 60 * 60 * 1000;

type
  EUpdate = class(Exception);

  TUpdateInfo = record
    Version, Url, Sha256, Notes: string;
    Size: Int64;
  end;

{ < 0, 0 or > 0 as A is older, the same or newer than B ("0.10.0" > "0.9.1"). }
function CompareVersions(const A, B: string): Integer;
{ The fields of a manifest; raises EUpdate on one that is not whole. }
function ParseManifest(const Json: string): TUpdateInfo;
{ True when the manifest is signed by both keys (base64): Signature by the Ed25519 Key and
  MLDSASignature by the ML-DSA-65 MLDSAKey. }
function SignedByPublisher(const Manifest, Signature, MLDSASignature: RawByteString; const Key: string = PublisherKey;
  const MLDSAKey: string = PublisherMLDSAKey): Boolean;
{ True when the feed has a version newer than Current, signed by Key and MLDSAKey (base64). A feed
  without a manifest (404: no release of the app yet) is no update; a missing or bad signature
  raises EUpdate. }
function CheckUpdate(const Feed, Current: string; out Info: TUpdateInfo; const Key: string = PublisherKey;
  const MLDSAKey: string = PublisherMLDSAKey): Boolean;
{ Downloads the installer into Dir and checks it; answers its path. }
function DownloadUpdate(const Info: TUpdateInfo; const Dir: string): string;
{ The folder of the downloads (in the temporary folder of the user). }
function UpdateDir: string;
{ Runs the installer silently, without waiting: it closes this app and opens the new one. }
procedure StartInstaller(const Path: string);

implementation

uses
  Classes, fpjson, jsonparser, fphttpclient, base64, process, uTls, uSignature;

function CompareVersions(const A, B: string): Integer;
var
  PA, PB: TStringArray;
  I, X, Y: Integer;
begin
  PA := A.Split(['.']);
  PB := B.Split(['.']);
  for I := 0 to 2 do
  begin
    X := 0;
    Y := 0;
    if I < Length(PA) then
      X := StrToIntDef(PA[I], 0);
    if I < Length(PB) then
      Y := StrToIntDef(PB[I], 0);
    if X <> Y then
      Exit(X - Y);
  end;
  Result := 0;
end;

function IsVersion(const Text: string): Boolean;
var
  Parts: TStringArray;
  Part: string;
  C: Char;
begin
  Parts := Text.Split(['.']);
  Result := Length(Parts) = 3;
  for Part in Parts do
  begin
    if (Part = '') or (Length(Part) > 4) then
      Exit(False);
    for C in Part do
      if not (C in ['0'..'9']) then
        Exit(False);
  end;
end;

function IsLocal(const Url: string): Boolean;
begin
  Result := (Pos('http://127.0.0.1:', Url) = 1) or (Pos('http://localhost:', Url) = 1);
end;

function ParseManifest(const Json: string): TUpdateInfo;
var
  Data: TJSONData;
  Root: TJSONObject;
  C: Char;
begin
  Result := Default(TUpdateInfo);
  try
    Data := GetJSON(Json);
  except
    on E: Exception do
      raise EUpdate.Create('O manifesto da atualização não é um JSON.');
  end;
  try
    if not (Data is TJSONObject) then
      raise EUpdate.Create('O manifesto da atualização não é um objeto.');
    Root := TJSONObject(Data);
    Result.Version := Root.Get('version', '');
    Result.Url := Root.Get('url', '');
    Result.Sha256 := LowerCase(Root.Get('sha256', ''));
    Result.Notes := Root.Get('notes', '');
    Result.Size := Root.Get('size', Int64(0));
  finally
    Data.Free;
  end;
  if not IsVersion(Result.Version) then
    raise EUpdate.Create('O manifesto traz uma versão inválida.');
  // Only over TLS (the local server of the tests aside)
  if (Pos('https://', Result.Url) <> 1) and not IsLocal(Result.Url) then
    raise EUpdate.Create('O endereço do instalador não é HTTPS.');
  if Length(Result.Sha256) <> 64 then
    raise EUpdate.Create('O manifesto traz um SHA-256 inválido.');
  for C in Result.Sha256 do
    if not (C in ['0'..'9', 'a'..'f']) then
      raise EUpdate.Create('O manifesto traz um SHA-256 inválido.');
  if Result.Size <= 0 then
    raise EUpdate.Create('O manifesto traz um tamanho inválido.');
end;

function NewClient: TFPHTTPClient;
begin
  Result := NewHttpClient;
  // GitHub answers the latest/download links with a redirect to its storage
  Result.AllowRedirect := True;
  Result.MaxRedirects := 5;
  Result.AddHeader('User-Agent', 'decisao-desktop/' + AppVersion);
  Result.IOTimeout := 60000;
end;

{ The body as it came, byte by byte (the signature is over those bytes). }
function Fetch(Client: TFPHTTPClient; const Url: string; out Found: Boolean): RawByteString;
var
  Stream: TMemoryStream;
begin
  Result := '';
  Stream := TMemoryStream.Create;
  try
    Client.HTTPMethod('GET', Url, Stream, [200, 404]);
    Found := Client.ResponseStatusCode = 200;
    SetLength(Result, Stream.Size);
    if Stream.Size > 0 then
      Move(Stream.Memory^, Result[1], Stream.Size);
  finally
    Stream.Free;
  end;
end;

function SignedByPublisher(const Manifest, Signature, MLDSASignature: RawByteString; const Key: string;
  const MLDSAKey: string): Boolean;
begin
  // Both, always: one alone is a forgery as good as none
  Result := (MLDSAKey <> '') and
    VerifyEd25519(Manifest, DecodeStringBase64(Trim(Signature)), DecodeStringBase64(Key)) and
    VerifyMLDSA65(Manifest, DecodeStringBase64(Trim(MLDSASignature)), DecodeStringBase64(MLDSAKey));
end;

function CheckUpdate(const Feed, Current: string; out Info: TUpdateInfo; const Key: string;
  const MLDSAKey: string): Boolean;
var
  Client: TFPHTTPClient;
  Manifest, Signature, MLDSASignature: RawByteString;
  Found: Boolean;
begin
  Info := Default(TUpdateInfo);
  if MLDSAKey = '' then
    raise EUpdate.Create('Este app não tem a chave pós-quântica das atualizações (ML-DSA).');
  Client := NewClient;
  try
    Manifest := Fetch(Client, Feed, Found);
    if not Found then
      Exit(False);
    Signature := Fetch(Client, Feed + SignatureSuffix, Found);
    if not Found then
      raise EUpdate.Create('A atualização não tem assinatura.');
    MLDSASignature := Fetch(Client, Feed + MLDSASignatureSuffix, Found);
    if not Found then
      raise EUpdate.Create('A atualização não tem a assinatura pós-quântica (ML-DSA): ela foi ignorada.');
  finally
    Client.Free;
  end;
  if not SignedByPublisher(Manifest, Signature, MLDSASignature, Key, MLDSAKey) then
    raise EUpdate.Create('A assinatura da atualização não confere: ela foi ignorada.');
  Info := ParseManifest(Manifest);
  Result := CompareVersions(Info.Version, Current) > 0;
end;

function UpdateDir: string;
begin
  Result := IncludeTrailingPathDelimiter(GetTempDir(False)) + 'decisao-update\';
end;

function DownloadUpdate(const Info: TUpdateInfo; const Dir: string): string;
var
  Client: TFPHTTPClient;
  Partial: string;
  Size: Int64;
  Stream: TFileStream;
begin
  ForceDirectories(Dir);
  Result := IncludeTrailingPathDelimiter(Dir) + 'decisao-setup-' + Info.Version + '.exe';
  Partial := Result + '.part';
  DeleteFile(Partial);
  Client := NewClient;
  try
    Client.IOTimeout := 120000;
    Client.Get(Info.Url, Partial);
  finally
    Client.Free;
  end;
  try
    Stream := TFileStream.Create(Partial, fmOpenRead or fmShareDenyWrite);
    try
      Size := Stream.Size;
    finally
      Stream.Free;
    end;
    if Size <> Info.Size then
      raise EUpdate.CreateFmt('O instalador baixado tem %d bytes e deveria ter %d.', [Size, Info.Size]);
    if FileSha256(Partial) <> Info.Sha256 then
      raise EUpdate.Create('O instalador baixado não confere com o SHA-256 da atualização.');
  except
    DeleteFile(Partial);
    raise;
  end;
  DeleteFile(Result);
  if not RenameFile(Partial, Result) then
    raise EUpdate.Create('Não foi possível guardar o instalador baixado.');
end;

procedure StartInstaller(const Path: string);
var
  P: TProcess;
begin
  P := TProcess.Create(nil);
  try
    P.Executable := Path;
    P.Parameters.Add('/VERYSILENT');
    P.Parameters.Add('/SUPPRESSMSGBOXES');
    P.Parameters.Add('/NORESTART');
    P.Parameters.Add('/CLOSEAPPLICATIONS');
    P.Options := [];
    P.Execute;
  finally
    P.Free;
  end;
end;

end.
