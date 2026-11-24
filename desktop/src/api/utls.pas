{ HTTPS that checks the server (docs/12 §1). The fphttpclient of FPC 3.2.2 does not verify the
  certificate by default; here every HTTPS connection:
  - verifies the chain against the roots of Windows (the ROOT store, exported to a PEM file when the
    app opens) plus the Mozilla bundle in the exe (res/cacert.pem), for a root Windows has not
    downloaded yet;
  - checks the host name with X509_check_host, which OpenSSL does not do by itself.
  A certificate that fails either closes the connection before any byte of the request is sent. }
unit uTls;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, ssockets, fphttpclient;

{ Writes the roots (Windows and the bundle) to RootsFile and loads OpenSSL; call once at start. }
procedure SetupTls(const RootsFile: string);
type
  THttpClientClass = class of TFPHTTPClient;

  { A client whose read can be ended from another thread (the stream of the events): Windows does
    not wake a blocked recv on a shutdown, so its sockets wait with select, a quarter of a second
    at a time, and Cut is seen between two waits. }
  TCuttableHttpClient = class(TFPHTTPClient)
  private
    FCut: LongInt;
  public
    { From another thread: the read in progress fails within 250 ms, and so does the next. }
    procedure Cut;
    function IsCut: Boolean;
  end;

{ An HTTP client whose HTTPS connections are verified (the caller frees it); of AClass when given. }
function NewHttpClient(AClass: THttpClientClass = nil): TFPHTTPClient;
{ How many roots SetupTls wrote (for the tests and the log). }
function RootCount: Integer;

implementation

uses
  Windows, WinSock2, base64, LResources, openssl, fpopenssl, sslsockets, opensslsockets;

type
  PCertContext = ^TCertContext;
  TCertContext = record
    dwCertEncodingType: DWORD;
    pbCertEncoded: PByte;
    cbCertEncoded: DWORD;
    pCertInfo: Pointer;
    hCertStore: THandle;
  end;

  TGet1PeerCertificate = function(ssl: PSSL): PX509; cdecl;
  TX509CheckHost = function(x: PX509; chk: PAnsiChar; chklen: PtrUInt; flags: Cardinal; peername: PPAnsiChar): Integer; cdecl;
  TX509Free = procedure(x: PX509); cdecl;

  { The OpenSSL handler that also checks the host name of the certificate. }
  TVerifiedHandler = class(TOpenSSLSocketHandler)
  private
    FClient: TCuttableHttpClient;
  protected
    function DoVerifyCert: Boolean; override;
  public
    function Recv(const Buffer; Count: Integer): Integer; override;
  end;

  { Plain HTTP (the tests, a local API), cuttable as well. }
  TPlainHandler = class(TSocketHandler)
  private
    FClient: TCuttableHttpClient;
  public
    function Recv(const Buffer; Count: Integer): Integer; override;
  end;

  THandlerFactory = class
    procedure GetHandler(Sender: TObject; const UseSSL: Boolean; out AHandler: TSocketHandler);
  end;

function CertOpenSystemStoreW(hProv: THandle; szSubsystemProtocol: PWideChar): THandle; stdcall; external 'crypt32.dll';
function CertEnumCertificatesInStore(hCertStore: THandle; pPrevCertContext: PCertContext): PCertContext; stdcall; external 'crypt32.dll';
function CertCloseStore(hCertStore: THandle; dwFlags: DWORD): BOOL; stdcall; external 'crypt32.dll';

var
  Roots: string;
  Roots_Count: Integer;
  Factory: THandlerFactory;
  Get1PeerCertificate: TGet1PeerCertificate;
  X509CheckHost: TX509CheckHost;
  X509Free: TX509Free;

function RootCount: Integer;
begin
  Result := Roots_Count;
end;

function WindowsRoots(Lines: TStrings): Integer;
var
  Store: THandle;
  Cert: PCertContext;
  Der: RawByteString;
  Encoded: string;
  I: Integer;
begin
  Result := 0;
  Store := CertOpenSystemStoreW(0, 'ROOT');
  if Store = 0 then
    Exit;
  try
    Cert := nil;
    repeat
      Cert := CertEnumCertificatesInStore(Store, Cert);
      if Cert = nil then
        Break;
      SetLength(Der, Cert^.cbCertEncoded);
      Move(Cert^.pbCertEncoded^, Der[1], Cert^.cbCertEncoded);
      Encoded := EncodeStringBase64(Der);
      Lines.Add('-----BEGIN CERTIFICATE-----');
      I := 1;
      while I <= Length(Encoded) do
      begin
        Lines.Add(Copy(Encoded, I, 64));
        Inc(I, 64);
      end;
      Lines.Add('-----END CERTIFICATE-----');
      Inc(Result);
    until False;
  finally
    CertCloseStore(Store, 0);
  end;
end;

function BundledRoots(Lines: TStrings): Integer;
var
  Resource: TLResource;
  Bundle: TStringList;
  Line: string;
begin
  Result := 0;
  Resource := LazarusResources.Find('cacert');
  if Resource = nil then
    Exit;
  Bundle := TStringList.Create;
  try
    Bundle.Text := Resource.Value;
    for Line in Bundle do
    begin
      Lines.Add(Line);
      if Line = '-----END CERTIFICATE-----' then
        Inc(Result);
    end;
  finally
    Bundle.Free;
  end;
end;

procedure SetupTls(const RootsFile: string);
var
  Lines: TStringList;
  Ssl, Crypto: HMODULE;
begin
  Lines := TStringList.Create;
  try
    Roots_Count := WindowsRoots(Lines) + BundledRoots(Lines);
    ForceDirectories(ExtractFilePath(RootsFile));
    Lines.SaveToFile(RootsFile);
  finally
    Lines.Free;
  end;
  Roots := RootsFile;
  if not InitSSLInterface then
    raise Exception.Create('O OpenSSL não pôde ser carregado.');
  Ssl := GetModuleHandle(PChar(DLLSSLName));
  Crypto := GetModuleHandle(PChar(DLLUtilName));
  Pointer(Get1PeerCertificate) := GetProcAddress(Ssl, 'SSL_get1_peer_certificate');
  Pointer(X509CheckHost) := GetProcAddress(Crypto, 'X509_check_host');
  Pointer(X509Free) := GetProcAddress(Crypto, 'X509_free');
  if (Pointer(Get1PeerCertificate) = nil) or (Pointer(X509CheckHost) = nil) or (Pointer(X509Free) = nil) then
    raise Exception.Create('O OpenSSL carregado não é o 3.x.');
end;

function TVerifiedHandler.DoVerifyCert: Boolean;
var
  Cert: PX509;
  Host: AnsiString;
begin
  Result := False;
  if not (Socket is TInetSocket) or (SSL = nil) then
    Exit;
  Host := AnsiString(TInetSocket(Socket).Host);
  Cert := Get1PeerCertificate(SSL.FSSL);
  if Cert = nil then
    Exit;
  try
    Result := X509CheckHost(Cert, PAnsiChar(Host), Length(Host), 0, nil) = 1;
  finally
    X509Free(Cert);
  end;
  Result := Result and inherited DoVerifyCert;
end;

procedure TCuttableHttpClient.Cut;
begin
  InterLockedExchange(FCut, 1);
  Terminate;
end;

function TCuttableHttpClient.IsCut: Boolean;
begin
  Result := InterLockedCompareExchange(FCut, 0, 0) = 1;
end;

{ True when there is something to read (or the socket failed, which recv then reports); False when
  the client was cut or nothing came within the IOTimeout of the socket. }
function ReadyToRead(Handler: TSocketHandler; Client: TCuttableHttpClient): Boolean;
var
  Fds: TFDSet;
  Wait: TTimeVal;
  Waited, Limit: Integer;
begin
  if Client = nil then
    Exit(True);
  Waited := 0;
  Limit := Handler.Socket.IOTimeout;
  repeat
    if Client.IsCut then
      Exit(False);
    // Bytes OpenSSL already decrypted are not seen by select
    if Handler.BytesAvailable > 0 then
      Exit(True);
    FD_ZERO(Fds);
    FD_SET(Handler.Socket.Handle, Fds);
    Wait.tv_sec := 0;
    Wait.tv_usec := 250000;
    if select(0, @Fds, nil, nil, @Wait) <> 0 then
      Exit(not Client.IsCut);
    Inc(Waited, 250);
  until (Limit > 0) and (Waited >= Limit);
  Result := False;
end;

function TVerifiedHandler.Recv(const Buffer; Count: Integer): Integer;
begin
  if not ReadyToRead(Self, FClient) then
    Exit(-1);
  Result := inherited Recv(Buffer, Count);
end;

function TPlainHandler.Recv(const Buffer; Count: Integer): Integer;
begin
  if not ReadyToRead(Self, FClient) then
    Exit(-1);
  Result := inherited Recv(Buffer, Count);
end;

procedure THandlerFactory.GetHandler(Sender: TObject; const UseSSL: Boolean; out AHandler: TSocketHandler);
var
  Handler: TVerifiedHandler;
  Client: TCuttableHttpClient;
begin
  Client := nil;
  if Sender is TCuttableHttpClient then
    Client := TCuttableHttpClient(Sender);
  if not UseSSL then
  begin
    AHandler := TPlainHandler.Create;
    TPlainHandler(AHandler).FClient := Client;
    Exit;
  end;
  if Roots = '' then
    raise Exception.Create('SetupTls não foi chamado.');
  Handler := TVerifiedHandler.Create;
  Handler.VerifyPeerCert := True;
  Handler.SendHostAsSNI := True;
  Handler.CertificateData.CertCA.FileName := Roots;
  Handler.FClient := Client;
  AHandler := Handler;
end;

function NewHttpClient(AClass: THttpClientClass): TFPHTTPClient;
begin
  if AClass = nil then
    AClass := TFPHTTPClient;
  Result := AClass.Create(nil);
  Result.OnGetSocketHandler := @Factory.GetHandler;
  Result.ConnectTimeout := 10000;
  Result.IOTimeout := 30000;
  Result.KeepConnection := False;
end;

initialization
  Factory := THandlerFactory.Create;
  {$I ../../res/cacert.lrs}

finalization
  Factory.Free;

end.
