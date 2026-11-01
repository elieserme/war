program dfeapi;
{ DFe API - REST service for issuing Brazilian NF-e and NFS-e documents.

  Configuration is read from environment variables (optionally from a .env
  file). See .env.example and README.md.

  Build (mock backend):
    fpc -Mdelphi -Fuapi/src -Fuvendor/horse/src api/dfeapi.lpr

  Build with the real ACBr backend:
    fpc -Mdelphi -dUSE_ACBR -Fuapi/src -Fuvendor/horse/src \
        -Fu<acbr>/Fontes -Fu<acbr>/Fontes/ACBrDFe ... api/dfeapi.lpr
  (see Makefile / README for the full ACBr unit search path) }

{$MODE DELPHI}{$H+}

uses
  {$IFDEF UNIX}
  cthreads,
  {$ENDIF}
  SysUtils,
  Horse,
  DFe.Types,
  DFe.Config,
  DFe.Log,
  DFe.Storage,
  DFe.Services,
  DFe.Http;

var
  Config: TDFeConfig;
  Store: TDFeStore;
  Services: TDFeServices;
begin
  Config := nil;
  Store := nil;
  Services := nil;
  try
    Config := TDFeConfig.Create;
    ConfigureLog(Config.LogLevel);
    Config.EnsureDirectories;

    LogInfo('starting dfe-api', Format(
      '{"version":"%s","backend":"%s","host":"%s","port":%d}',
      [DFE_API_VERSION, BackendToStr(Config.Backend), Config.Host, Config.Port]));

    Store := TDFeStore.Create(Config.DbPath);
    Services := TDFeServices.Create(Config, Store);
    RegisterRoutes(Config, Services);

    THorse.Host := Config.Host;
    THorse.Port := Config.Port;
    THorse.Listen;

    LogInfo('dfe-api stopped', '');
  except
    on E: Exception do
    begin
      LogException('fatal error', E);
      Halt(1);
    end;
  end;

  Services.Free;
  Store.Free;
  Config.Free;
end.
