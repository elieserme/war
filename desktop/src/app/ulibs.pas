{ The native libraries of the app (docs/12 §1): sqlite3.dll and the OpenSSL 3 DLLs, next to the exe
  when installed, or in desktop/dll/<cpu>-<os> while developing (the exe in desktop/bin/<cpu>-<os>).
  The folder found goes to SetDllDirectory, so the LoadLibrary of SQLdb and of the openssl unit find
  them, and the openssl unit is told the OpenSSL 3 names (FPC 3.2.2 looks for 1.1 by default). }
unit uLibs;

{$mode objfpc}{$H+}

interface

const
  Target = {$I %FPCTARGETCPU%} + '-' + {$I %FPCTARGETOS%};

{ The folder of the DLLs, or '' when none has sqlite3.dll. }
function NativeLibDir: string;
{ Points the loader to NativeLibDir and sets the names of OpenSSL 3; raises when the DLLs are missing. }
procedure SetupNativeLibs;

implementation

uses
  Windows, SysUtils, openssl;

const
  // The names of the OpenSSL 3 builds for Windows (the x64 ones end in -x64)
  SslDll = {$IFDEF WIN64}'libssl-3-x64.dll'{$ELSE}'libssl-3.dll'{$ENDIF};
  CryptoDll = {$IFDEF WIN64}'libcrypto-3-x64.dll'{$ELSE}'libcrypto-3.dll'{$ENDIF};

function SetDllDirectoryW(lpPathName: PWideChar): BOOL; stdcall; external 'kernel32.dll';

function NativeLibDir: string;
var
  Exe: string;
  Candidate: string;
begin
  Exe := ExtractFilePath(ParamStr(0));
  // Installed (next to the exe), the app in desktop\bin\<target>, the tests in desktop\tests\bin\<target>
  for Candidate in [Exe, Exe + '..\..\dll\' + Target + '\', Exe + '..\..\..\dll\' + Target + '\'] do
    if FileExists(Candidate + 'sqlite3.dll') then
      Exit(ExpandFileName(Candidate));
  Result := '';
end;

procedure SetupNativeLibs;
var
  Dir: string;
begin
  Dir := NativeLibDir;
  if Dir = '' then
    raise Exception.Create('As bibliotecas do app (sqlite3.dll e OpenSSL) não foram encontradas junto do programa.');
  SetDllDirectoryW(PWideChar(UnicodeString(ExcludeTrailingPathDelimiter(Dir))));
  DLLSSLName := SslDll;
  DLLSSLName2 := SslDll;
  DLLSSLName3 := SslDll;
  DLLUtilName := CryptoDll;
  DLLUtilName2 := CryptoDll;
end;

end.
