{ The automatic update (docs/12 §11): the versions, SHA-256, Ed25519 and ML-DSA-65 from OpenSSL
  (with the vector of RFC 8032, the same Ed25519 of node in tools/release.mjs; the ML-DSA of node is
  checked by TheReleaseToolSignsAsTheApp), the manifest, and the whole path against the fake server
  playing GitHub (the latest/download redirects): a newer version signed with both keys is found
  and its installer downloaded and checked; the same or an older one is no update; a forged
  manifest, one without the ML-DSA signature or with only one good signature, and a tampered
  installer are refused. }
unit testUpdate;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry, testFakeApi, uSignature, uUpdate;

type
  TUpdateTest = class(TTestCase)
  private
    FSigner: TMLDSA65Key;
    function Seed: RawByteString;
    function Manifest(const Version, Url: string; const Installer: RawByteString): string;
    { The keys of the tests, in base64 as the app keeps them. }
    function TestKey: string;
    function TestMLDSAKey: string;
    { The fake as the releases of GitHub, the manifest signed by both keys of the tests. }
    procedure PublishSigned(Fake: TFakeApi; const Text: string; const Payload: RawByteString; const Version: string);
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure TheVersionsCompare;
    procedure TheHashAndTheSignature;
    procedure TheMLDSASignature;
    procedure TheManifestIsChecked;
    procedure TheBuiltInKeyAndFeed;
    procedure ANewerSignedVersionIsDownloaded;
    procedure TheSameOrAnOlderVersionIsNoUpdate;
    procedure AForgedManifestIsRefused;
    procedure BothSignaturesAreRequired;
    procedure ATamperedInstallerIsRefused;
    { With DESKTOP_RELEASE_DIR (release<version> of tools/release.mjs): the manifest signed by node
      checks with the keys built in the app, and the installer with its SHA-256. }
    procedure TheReleaseBuiltIsTrusted;
    { With DESKTOP_SIGNTEST_DIR (node tools/release.mjs selftest <dir>, in the CI of every push): the
      Ed25519 and ML-DSA-65 signatures of node, with its throwaway keys, check with the code of the
      app, and a changed manifest does not. }
    procedure TheReleaseToolSignsAsTheApp;
    { With DESKTOP_LIVE_UPDATE=1: the real feed on GitHub (TLS, the redirects, the signature) and
      the download of the real installer. }
    procedure TheLiveFeedIsTrusted;
  end;

implementation

uses
  base64, testCore;

const
  Installer: RawByteString = 'MZ' + #0#1#2#3 + 'o instalador de teste' + #13#10#0#255;

function TUpdateTest.Seed: RawByteString;
begin
  Result := HexToBytes('4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb');
end;

function TUpdateTest.Manifest(const Version, Url: string; const Installer: RawByteString): string;
begin
  Result := Format('{"version":"%s","url":"%s","sha256":"%s","size":%d,"notes":"Correções no PDV."}' + #10,
    [Version, Url, Sha256Hex(Installer), Length(Installer)]);
end;

function Root(Fake: TFakeApi): string;
begin
  // The fake answers at /v1 for the API; the files are at its root
  Result := Fake.Url;
  if Copy(Result, Length(Result) - 2, 3) = '/v1' then
    SetLength(Result, Length(Result) - 3);
end;

function SizeOf(const Path: string): Int64;
var
  Stream: TFileStream;
begin
  Stream := TFileStream.Create(Path, fmOpenRead or fmShareDenyNone);
  try
    Result := Stream.Size;
  finally
    Stream.Free;
  end;
end;

{ The fake server as the releases of GitHub: latest/download redirects to the files of v<Version>. }
procedure Publish(Fake: TFakeApi; const Text: string; const Signature, MLDSASignature: RawByteString;
  const Setup: RawByteString; const Version: string);
var
  Base: string;
begin
  Base := '/releases/download/v' + Version + '/';
  Fake.AddRedirect('/releases/latest/download/latest.json', Root(Fake) + Base + 'latest.json');
  Fake.AddRedirect('/releases/latest/download/latest.json.sig', Root(Fake) + Base + 'latest.json.sig');
  Fake.AddRedirect('/releases/latest/download/latest.json.mldsa.sig', Root(Fake) + Base + 'latest.json.mldsa.sig');
  Fake.AddFile(Base + 'latest.json', Text);
  if Signature <> '' then
    Fake.AddFile(Base + 'latest.json.sig', EncodeStringBase64(Signature) + #10);
  if MLDSASignature <> '' then
    Fake.AddFile(Base + 'latest.json.mldsa.sig', EncodeStringBase64(MLDSASignature) + #10);
  Fake.AddFile(Base + 'decisao-setup-' + Version + '.exe', Setup);
end;

{ A whole file, byte by byte. }
function LoadFile(const Path: string): RawByteString;
var
  Stream: TFileStream;
begin
  Result := '';
  Stream := TFileStream.Create(Path, fmOpenRead or fmShareDenyNone);
  try
    SetLength(Result, Stream.Size);
    if Stream.Size > 0 then
      Stream.ReadBuffer(Result[1], Stream.Size);
  finally
    Stream.Free;
  end;
end;

procedure TUpdateTest.SetUp;
begin
  FSigner := TMLDSA65Key.Create;
end;

procedure TUpdateTest.TearDown;
begin
  FreeAndNil(FSigner);
end;

function TUpdateTest.TestKey: string;
begin
  Result := EncodeStringBase64(PublicKeyOf(Seed));
end;

function TUpdateTest.TestMLDSAKey: string;
begin
  Result := EncodeStringBase64(FSigner.PublicKey);
end;

procedure TUpdateTest.PublishSigned(Fake: TFakeApi; const Text: string; const Payload: RawByteString;
  const Version: string);
begin
  Publish(Fake, Text, SignEd25519(Text, Seed), FSigner.Sign(Text), Payload, Version);
end;



procedure TUpdateTest.TheVersionsCompare;
begin
  AssertTrue(CompareVersions('0.10.0', '0.9.1') > 0);
  AssertTrue(CompareVersions('0.1.0', '0.1.1') < 0);
  AssertEquals(0, CompareVersions('1.2.3', '1.2.3'));
  AssertTrue(CompareVersions('2.0.0', '1.99.99') > 0);
end;

procedure TUpdateTest.TheHashAndTheSignature;
var
  Signature, Key: RawByteString;
begin
  AssertEquals('ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad', Sha256Hex('abc'));
  AssertEquals('e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855', Sha256Hex(''));
  // RFC 8032, 7.1, test 1 (the empty message)
  AssertTrue('RFC 8032', VerifyEd25519('',
    HexToBytes('e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b'),
    HexToBytes('d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a')));
  AssertTrue('the public key of the RFC seed',
    PublicKeyOf(HexToBytes('9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60')) =
    HexToBytes('d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a'));
  AssertTrue('the signature of the RFC',
    SignEd25519('', HexToBytes('9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60')) =
    HexToBytes('e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b'));
  Key := PublicKeyOf(Seed);
  AssertEquals(32, Length(Key));
  Signature := SignEd25519('{"version":"0.2.0"}', Seed);
  AssertEquals(64, Length(Signature));
  AssertTrue(VerifyEd25519('{"version":"0.2.0"}', Signature, Key));
  AssertFalse('a changed byte', VerifyEd25519('{"version":"0.3.0"}', Signature, Key));
  AssertFalse('another key', VerifyEd25519('{"version":"0.2.0"}', Signature,
    HexToBytes('d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a')));
  AssertFalse('a short signature', VerifyEd25519('{"version":"0.2.0"}', Copy(Signature, 1, 63), Key));
end;

procedure TUpdateTest.TheMLDSASignature;
var
  Signature, Pub: RawByteString;
  Other: TMLDSA65Key;
begin
  Pub := FSigner.PublicKey;
  AssertEquals(MLDSA65PublicKeySize, Length(Pub));
  Signature := FSigner.Sign('{"version":"0.2.0"}');
  AssertEquals(MLDSA65SignatureSize, Length(Signature));
  AssertTrue(VerifyMLDSA65('{"version":"0.2.0"}', Signature, Pub));
  AssertTrue('the empty message', VerifyMLDSA65('', FSigner.Sign(''), Pub));
  AssertFalse('a changed byte', VerifyMLDSA65('{"version":"0.3.0"}', Signature, Pub));
  Signature[100] := AnsiChar(Ord(Signature[100]) xor 1);
  AssertFalse('a damaged signature', VerifyMLDSA65('{"version":"0.2.0"}', Signature, Pub));
  Signature := FSigner.Sign('{"version":"0.2.0"}');
  AssertFalse('a short signature', VerifyMLDSA65('{"version":"0.2.0"}', Copy(Signature, 1, MLDSA65SignatureSize - 1), Pub));
  AssertFalse('a short key', VerifyMLDSA65('{"version":"0.2.0"}', Signature, Copy(Pub, 1, MLDSA65PublicKeySize - 1)));
  Other := TMLDSA65Key.Create;
  try
    AssertFalse('another key', VerifyMLDSA65('{"version":"0.2.0"}', Signature, Other.PublicKey));
    AssertFalse('an Ed25519 signature', VerifyMLDSA65('{"version":"0.2.0"}', SignEd25519('{"version":"0.2.0"}', Seed), Pub));
  finally
    Other.Free;
  end;
end;

procedure TUpdateTest.TheManifestIsChecked;
var
  Info: TUpdateInfo;

  procedure Refused(const Json, Why: string);
  begin
    try
      ParseManifest(Json);
      Fail('taken: ' + Why);
    except
      on EUpdate do
        ;
    end;
  end;

begin
  Info := ParseManifest(Manifest('0.2.0', 'https://github.com/decisao/atende-windows/releases/download/v0.2.0/decisao-setup-0.2.0.exe', Installer));
  AssertEquals('0.2.0', Info.Version);
  AssertEquals(Length(Installer), Info.Size);
  AssertEquals('Correções no PDV.', Info.Notes);
  Refused(Manifest('0.2.0', 'http://exemplo.com/setup.exe', Installer), 'http');
  Refused(Manifest('0.2', 'https://exemplo.com/setup.exe', Installer), 'version');
  Refused(Manifest('0.2.0-beta', 'https://exemplo.com/setup.exe', Installer), 'version');
  Refused('{"version":"0.2.0","url":"https://exemplo.com/s.exe","sha256":"abc","size":10}', 'sha256');
  Refused(Manifest('0.2.0', 'https://exemplo.com/setup.exe', ''), 'size');
  Refused('[1,2]', 'array');
  Refused('nada', 'not json');
end;

procedure TUpdateTest.TheBuiltInKeyAndFeed;
begin
  AssertEquals('an Ed25519 key', 32, Length(DecodeStringBase64(PublisherKey)));
  // Empty until node tools/release.mjs keygen-mldsa writes it (and then build requires it)
  if PublisherMLDSAKey <> '' then
    AssertEquals('an ML-DSA-65 key', MLDSA65PublicKeySize, Length(DecodeStringBase64(PublisherMLDSAKey)));
  AssertEquals('https://github.com/decisao/atende-windows/releases/latest/download/latest.json', DefaultFeed);
  AssertEquals(3, Length(AppVersion.Split(['.'])));
end;

procedure TUpdateTest.ANewerSignedVersionIsDownloaded;
var
  Fake: TFakeApi;
  Text, Dir, Path: string;
  Info: TUpdateInfo;
begin
  Fake := TFakeApi.Create;
  Dir := TempDir;
  try
    Text := Manifest('0.9.0', Root(Fake) + '/releases/download/v0.9.0/decisao-setup-0.9.0.exe', Installer);
    PublishSigned(Fake, Text, Installer, '0.9.0');
    AssertTrue(CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, TestMLDSAKey));
    AssertEquals('0.9.0', Info.Version);
    Path := DownloadUpdate(Info, Dir);
    AssertEquals(Dir + 'decisao-setup-0.9.0.exe', Path);
    AssertEquals(Sha256Hex(Installer), FileSha256(Path));
    AssertFalse('no part left', FileExists(Path + '.part'));
    AssertEquals(Length(Installer), SizeOf(Path));
  finally
    DeleteFile(Dir + 'decisao-setup-0.9.0.exe');
    RemoveDir(Dir);
    Fake.Free;
  end;
end;

procedure TUpdateTest.TheSameOrAnOlderVersionIsNoUpdate;
var
  Fake: TFakeApi;
  Text: string;
  Info: TUpdateInfo;
begin
  Fake := TFakeApi.Create;
  try
    // No release of the app yet (the latest release has no latest.json): no update, no error
    AssertFalse(CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, TestMLDSAKey));
    Text := Manifest('0.9.0', Root(Fake) + '/releases/download/v0.9.0/decisao-setup-0.9.0.exe', Installer);
    PublishSigned(Fake, Text, Installer, '0.9.0');
    AssertFalse('the same', CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.9.0', Info, TestKey, TestMLDSAKey));
    AssertFalse('older', CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '1.0.0', Info, TestKey, TestMLDSAKey));
    AssertEquals('0.9.0', Info.Version);
  finally
    Fake.Free;
  end;
end;

procedure TUpdateTest.AForgedManifestIsRefused;
var
  Fake: TFakeApi;
  Text, Feed: string;
  Info: TUpdateInfo;
  Other: RawByteString;
begin
  Fake := TFakeApi.Create;
  try
    Feed := Root(Fake) + '/releases/latest/download/latest.json';
    Other := HexToBytes('9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60');
    Text := Manifest('0.9.0', Root(Fake) + '/releases/download/v0.9.0/decisao-setup-0.9.0.exe', Installer);
    // Signed by another key
    Publish(Fake, Text, SignEd25519(Text, Other), FSigner.Sign(Text), Installer, '0.9.0');
    try
      CheckUpdate(Feed, '0.1.0', Info, TestKey, TestMLDSAKey);
      Fail('a manifest of another key was taken');
    except
      on E: EUpdate do
        AssertTrue(E.Message, Pos('assinatura', E.Message) > 0);
    end;
    // Without a signature
    Fake.Free;
    Fake := TFakeApi.Create;
    Feed := Root(Fake) + '/releases/latest/download/latest.json';
    Publish(Fake, Text, '', '', Installer, '0.9.0');
    try
      CheckUpdate(Feed, '0.1.0', Info, TestKey, TestMLDSAKey);
      Fail('a manifest without signature was taken');
    except
      on E: EUpdate do
        AssertTrue(E.Message, Pos('assinatura', E.Message) > 0);
    end;
  finally
    Fake.Free;
  end;
end;

procedure TUpdateTest.BothSignaturesAreRequired;
var
  Fake: TFakeApi;
  Text: string;
  Info: TUpdateInfo;
  Other: TMLDSA65Key;

  { A fake of its own publishes the same manifest with these signatures ('' leaves the file out). }
  procedure Refused(const Signature, MLDSASignature: RawByteString; const Why: string);
  var
    Each: TFakeApi;
  begin
    Each := TFakeApi.Create;
    try
      Publish(Each, Text, Signature, MLDSASignature, Installer, '0.9.0');
      try
        CheckUpdate(Root(Each) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, TestMLDSAKey);
        Fail('taken: ' + Why);
      except
        on E: EUpdate do
          AssertTrue(Why + ': ' + E.Message, Pos('assinatura', E.Message) > 0);
      end;
    finally
      Each.Free;
    end;
  end;

begin
  // The manifest does not name the fake (CheckUpdate downloads nothing): the signatures are of
  // the very text each fake serves
  Text := Manifest('0.9.0', 'https://exemplo.com/decisao-setup-0.9.0.exe', Installer);
  Other := TMLDSA65Key.Create;
  Fake := TFakeApi.Create;
  try
    // Both good: taken
    Publish(Fake, Text, SignEd25519(Text, Seed), FSigner.Sign(Text), Installer, '0.9.0');
    AssertTrue(CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, TestMLDSAKey));
    // The good Ed25519 alone is never enough (a downgrade to the classical signature)
    Refused(SignEd25519(Text, Seed), '', 'without the ML-DSA signature');
    Refused(SignEd25519(Text, Seed), Other.Sign(Text), 'ML-DSA of another key');
    Refused(SignEd25519(Text, Seed), SignEd25519(Text, Seed), 'an Ed25519 signature in place of the ML-DSA one');
    // Nor the good ML-DSA alone (a flaw of ML-DSA is not enough either)
    Refused(SignEd25519(Text, HexToBytes('9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60')),
      FSigner.Sign(Text), 'Ed25519 of another key');
    Refused('', FSigner.Sign(Text), 'without the Ed25519 signature');
    // An app without the ML-DSA key takes no update at all
    try
      CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, '');
      Fail('an app without the ML-DSA key took an update');
    except
      on E: EUpdate do
        AssertTrue(E.Message, Pos('ML-DSA', E.Message) > 0);
    end;
  finally
    Fake.Free;
    Other.Free;
  end;
end;

procedure TUpdateTest.ATamperedInstallerIsRefused;
var
  Fake: TFakeApi;
  Text, Dir: string;
  Info: TUpdateInfo;
  Tampered: RawByteString;
begin
  Fake := TFakeApi.Create;
  Dir := TempDir;
  try
    Text := Manifest('0.9.0', Root(Fake) + '/releases/download/v0.9.0/decisao-setup-0.9.0.exe', Installer);
    // The same size, another content
    Tampered := Installer;
    Tampered[3] := 'X';
    PublishSigned(Fake, Text, Tampered, '0.9.0');
    AssertTrue(CheckUpdate(Root(Fake) + '/releases/latest/download/latest.json', '0.1.0', Info, TestKey, TestMLDSAKey));
    try
      DownloadUpdate(Info, Dir);
      Fail('a tampered installer was taken');
    except
      on E: EUpdate do
        AssertTrue(E.Message, Pos('SHA-256', E.Message) > 0);
    end;
    AssertFalse(FileExists(Dir + 'decisao-setup-0.9.0.exe'));
    AssertFalse(FileExists(Dir + 'decisao-setup-0.9.0.exe.part'));
    // Another size
    Fake.AddFile('/releases/download/v0.9.0/decisao-setup-0.9.0.exe', Installer + 'mais');
    try
      DownloadUpdate(Info, Dir);
      Fail('an installer of another size was taken');
    except
      on E: EUpdate do
        AssertTrue(E.Message, Pos('bytes', E.Message) > 0);
    end;
  finally
    RemoveDir(Dir);
    Fake.Free;
  end;
end;

procedure TUpdateTest.TheReleaseBuiltIsTrusted;
var
  Dir: string;
  Text: RawByteString;
  Info: TUpdateInfo;
begin
  Dir := GetEnvironmentVariable('DESKTOP_RELEASE_DIR');
  if Dir = '' then
    Exit;
  Dir := IncludeTrailingPathDelimiter(Dir);
  Text := LoadFile(Dir + 'latest.json');
  AssertTrue('the ML-DSA key in the app', PublisherMLDSAKey <> '');
  AssertTrue('signed by both keys of the app', SignedByPublisher(Text, LoadFile(Dir + 'latest.json.sig'),
    LoadFile(Dir + 'latest.json.mldsa.sig')));
  Info := ParseManifest(Text);
  AssertEquals(Info.Sha256, FileSha256(Dir + 'decisao-setup-' + Info.Version + '.exe'));
  AssertEquals(Info.Size, SizeOf(Dir + 'decisao-setup-' + Info.Version + '.exe'));
  AssertEquals('the version of the app built', AppVersion, Info.Version);
end;

procedure TUpdateTest.TheReleaseToolSignsAsTheApp;
var
  Dir: string;
  Text, Signature, MLDSASignature: RawByteString;
  Keys: TStringList;
begin
  Dir := GetEnvironmentVariable('DESKTOP_SIGNTEST_DIR');
  if Dir = '' then
    Exit;
  Dir := IncludeTrailingPathDelimiter(Dir);
  Text := LoadFile(Dir + 'latest.json');
  Signature := LoadFile(Dir + 'latest.json.sig');
  MLDSASignature := LoadFile(Dir + 'latest.json.mldsa.sig');
  Keys := TStringList.Create;
  try
    // The public keys of node: the Ed25519 one, then the ML-DSA-65 one (base64, as in uUpdate)
    Keys.LoadFromFile(Dir + 'keys.txt');
    AssertEquals('two keys', 2, Keys.Count);
    AssertEquals(32, Length(DecodeStringBase64(Keys[0])));
    AssertEquals(MLDSA65PublicKeySize, Length(DecodeStringBase64(Keys[1])));
    AssertEquals(MLDSA65SignatureSize, Length(DecodeStringBase64(Trim(MLDSASignature))));
    AssertTrue('the Ed25519 of node', VerifyEd25519(Text, DecodeStringBase64(Trim(Signature)), DecodeStringBase64(Keys[0])));
    AssertTrue('the ML-DSA-65 of node', VerifyMLDSA65(Text, DecodeStringBase64(Trim(MLDSASignature)),
      DecodeStringBase64(Keys[1])));
    AssertTrue('both', SignedByPublisher(Text, Signature, MLDSASignature, Keys[0], Keys[1]));
    AssertFalse('a changed manifest', SignedByPublisher(Text + ' ', Signature, MLDSASignature, Keys[0], Keys[1]));
    AssertTrue('a manifest of the release', ParseManifest(Text).Version <> '');
  finally
    Keys.Free;
  end;
end;

procedure TUpdateTest.TheLiveFeedIsTrusted;
var
  Info: TUpdateInfo;
  Dir, Path: string;
begin
  if GetEnvironmentVariable('DESKTOP_LIVE_UPDATE') = '' then
    Exit;
  AssertTrue('a version newer than 0.0.0', CheckUpdate(DefaultFeed, '0.0.0', Info));
  // The CI, after publishing: the feed is already the new version
  if GetEnvironmentVariable('DESKTOP_LIVE_VERSION') <> '' then
    AssertEquals('the latest release', GetEnvironmentVariable('DESKTOP_LIVE_VERSION'), Info.Version);
  AssertTrue(Pos('https://github.com/decisao/atende-windows/releases/download/v', Info.Url) = 1);
  Dir := TempDir;
  try
    Path := DownloadUpdate(Info, Dir);
    AssertEquals(Info.Sha256, FileSha256(Path));
    DeleteFile(Path);
  finally
    RemoveDir(Dir);
  end;
end;

initialization
  RegisterTest(TUpdateTest);

end.
