{ Bindings mínimos da OpenSSL 3 (libssl/libcrypto) usados pelo servidor HTTPS
  (TLS e mTLS do Authenticated Origin Pulls) e pela criptografia dos segredos
  guardados no SQLite (AES-256-GCM, SHA-256, RAND).

  O ACBr carrega a OpenSSL por conta própria (dlopen); estas declarações ligam
  o executável às mesmas bibliotecas (libssl.so.3, libcrypto.so.3). }
unit DFe.OpenSSL;

{$mode objfpc}{$H+}

interface

uses
  ctypes;

const
  LIBSSL = 'ssl';
  LIBCRYPTO = 'crypto';

  SSL_VERIFY_NONE = $00;
  SSL_VERIFY_PEER = $01;
  SSL_VERIFY_FAIL_IF_NO_PEER_CERT = $02;

  SSL_ERROR_NONE = 0;
  SSL_ERROR_SSL = 1;
  SSL_ERROR_WANT_READ = 2;
  SSL_ERROR_WANT_WRITE = 3;
  SSL_ERROR_SYSCALL = 5;
  SSL_ERROR_ZERO_RETURN = 6;

  SSL_CTRL_SET_MIN_PROTO_VERSION = 123;
  TLS1_2_VERSION = $0303;

  SSL_OP_NO_RENEGOTIATION = $40000000;
  SSL_CTRL_OPTIONS = 32;
  SSL_CTRL_SET_SESS_CACHE_MODE = 44;
  SSL_SESS_CACHE_SERVER = $0002;

  X509_V_OK = 0;

  EVP_CTRL_GCM_SET_IVLEN = $9;
  EVP_CTRL_GCM_GET_TAG = $10;
  EVP_CTRL_GCM_SET_TAG = $11;

type
  PSSL_CTX = Pointer;
  PSSL = Pointer;
  PSSL_METHOD = Pointer;
  PX509 = Pointer;
  PX509_NAME = Pointer;
  PEVP_CIPHER = Pointer;
  PEVP_CIPHER_CTX = Pointer;
  PEVP_MD = Pointer;

function OPENSSL_init_ssl(opts: cuint64; settings: Pointer): cint; cdecl; external LIBSSL;
function TLS_server_method: PSSL_METHOD; cdecl; external LIBSSL;
function SSL_CTX_new(meth: PSSL_METHOD): PSSL_CTX; cdecl; external LIBSSL;
procedure SSL_CTX_free(ctx: PSSL_CTX); cdecl; external LIBSSL;
function SSL_CTX_ctrl(ctx: PSSL_CTX; cmd: cint; larg: clong; parg: Pointer): clong; cdecl; external LIBSSL;
function SSL_CTX_use_certificate_chain_file(ctx: PSSL_CTX; const fname: PAnsiChar): cint; cdecl; external LIBSSL;
function SSL_CTX_use_PrivateKey_file(ctx: PSSL_CTX; const fname: PAnsiChar; typ: cint): cint; cdecl; external LIBSSL;
function SSL_CTX_check_private_key(ctx: PSSL_CTX): cint; cdecl; external LIBSSL;
function SSL_CTX_load_verify_locations(ctx: PSSL_CTX; const CAfile, CApath: PAnsiChar): cint; cdecl; external LIBSSL;
procedure SSL_CTX_set_verify(ctx: PSSL_CTX; mode: cint; cb: Pointer); cdecl; external LIBSSL;
procedure SSL_CTX_set_verify_depth(ctx: PSSL_CTX; depth: cint); cdecl; external LIBSSL;
function SSL_CTX_set_cipher_list(ctx: PSSL_CTX; const str: PAnsiChar): cint; cdecl; external LIBSSL;
function SSL_new(ctx: PSSL_CTX): PSSL; cdecl; external LIBSSL;
procedure SSL_free(ssl: PSSL); cdecl; external LIBSSL;
function SSL_set_fd(ssl: PSSL; fd: cint): cint; cdecl; external LIBSSL;
function SSL_accept(ssl: PSSL): cint; cdecl; external LIBSSL;
function SSL_read(ssl: PSSL; buf: Pointer; num: cint): cint; cdecl; external LIBSSL;
function SSL_write(ssl: PSSL; const buf: Pointer; num: cint): cint; cdecl; external LIBSSL;
function SSL_shutdown(ssl: PSSL): cint; cdecl; external LIBSSL;
function SSL_get_error(ssl: PSSL; ret: cint): cint; cdecl; external LIBSSL;
function SSL_pending(ssl: PSSL): cint; cdecl; external LIBSSL;
function SSL_get_verify_result(ssl: PSSL): clong; cdecl; external LIBSSL;
function SSL_get1_peer_certificate(ssl: PSSL): PX509; cdecl; external LIBSSL;

procedure X509_free(x: PX509); cdecl; external LIBCRYPTO;
function X509_get_subject_name(x: PX509): PX509_NAME; cdecl; external LIBCRYPTO;
function X509_NAME_oneline(a: PX509_NAME; buf: PAnsiChar; size: cint): PAnsiChar; cdecl; external LIBCRYPTO;
function ERR_get_error: culong; cdecl; external LIBCRYPTO;
procedure ERR_error_string_n(e: culong; buf: PAnsiChar; len: csize_t); cdecl; external LIBCRYPTO;
procedure ERR_clear_error; cdecl; external LIBCRYPTO;

function RAND_bytes(buf: Pointer; num: cint): cint; cdecl; external LIBCRYPTO;
function EVP_sha256: PEVP_MD; cdecl; external LIBCRYPTO;
function EVP_Digest(const data: Pointer; count: csize_t; md: Pointer; size: pcuint;
  typ: PEVP_MD; impl: Pointer): cint; cdecl; external LIBCRYPTO;
function HMAC(evp_md: PEVP_MD; const key: Pointer; key_len: cint; const d: Pointer;
  n: csize_t; md: Pointer; md_len: pcuint): Pointer; cdecl; external LIBCRYPTO;
function CRYPTO_memcmp(const a, b: Pointer; len: csize_t): cint; cdecl; external LIBCRYPTO;

function EVP_aes_256_gcm: PEVP_CIPHER; cdecl; external LIBCRYPTO;
function EVP_CIPHER_CTX_new: PEVP_CIPHER_CTX; cdecl; external LIBCRYPTO;
procedure EVP_CIPHER_CTX_free(ctx: PEVP_CIPHER_CTX); cdecl; external LIBCRYPTO;
function EVP_CIPHER_CTX_ctrl(ctx: PEVP_CIPHER_CTX; typ, arg: cint; ptr: Pointer): cint; cdecl; external LIBCRYPTO;
function EVP_EncryptInit_ex(ctx: PEVP_CIPHER_CTX; const cipher: PEVP_CIPHER; impl: Pointer;
  const key, iv: Pointer): cint; cdecl; external LIBCRYPTO;
function EVP_EncryptUpdate(ctx: PEVP_CIPHER_CTX; outp: Pointer; outl: pcint;
  const inp: Pointer; inl: cint): cint; cdecl; external LIBCRYPTO;
function EVP_EncryptFinal_ex(ctx: PEVP_CIPHER_CTX; outp: Pointer; outl: pcint): cint; cdecl; external LIBCRYPTO;
function EVP_DecryptInit_ex(ctx: PEVP_CIPHER_CTX; const cipher: PEVP_CIPHER; impl: Pointer;
  const key, iv: Pointer): cint; cdecl; external LIBCRYPTO;
function EVP_DecryptUpdate(ctx: PEVP_CIPHER_CTX; outp: Pointer; outl: pcint;
  const inp: Pointer; inl: cint): cint; cdecl; external LIBCRYPTO;
function EVP_DecryptFinal_ex(ctx: PEVP_CIPHER_CTX; outp: Pointer; outl: pcint): cint; cdecl; external LIBCRYPTO;

{ Última mensagem de erro da fila da OpenSSL (e limpa a fila) }
function OpenSSLLastError: string;

implementation

function OpenSSLLastError: string;
var
  e: culong;
  buf: array[0..255] of AnsiChar;
begin
  Result := '';
  repeat
    e := ERR_get_error;
    if e <> 0 then
    begin
      ERR_error_string_n(e, @buf[0], SizeOf(buf));
      if Result <> '' then
        Result := Result + '; ';
      Result := Result + string(PAnsiChar(@buf[0]));
    end;
  until e = 0;
end;

end.
