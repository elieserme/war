{ The tests of the desktop (docs/12 §8), FPCUnit in the console:
    lazbuild tests/decisao_tests.lpi && tests/bin/<cpu>-<os>/decisao_tests.exe --all --format=plain
  With DESKTOP_SNAPSHOTS=<folder>, the forms at 96, 144 and 192 DPI are saved there as PNG. }
program decisao_tests;

{$mode objfpc}{$H+}

uses
  Interfaces, Forms, SysUtils, consoletestrunner,
  uLibs, uConfig, uTls,
  testCore, testSession, testSync, testSale, testService, testUpdate, testForms;

var
  App: TTestRunner;
  Config: TAppConfig;

begin
  Application.Scaled := True;
  Application.Initialize;
  SetupNativeLibs;
  Config := TAppConfig.Create(IncludeTrailingPathDelimiter(GetTempDir) + 'decisao-desktop-tests');
  try
    SetupTls(Config.RootsFile);
  finally
    Config.Free;
  end;
  DefaultFormat := fPlain;
  DefaultRunAllTests := True;
  App := TTestRunner.Create(nil);
  App.Initialize;
  App.Title := 'decisao.net desktop';
  // A failed test makes the exit code 1 (the runner sets it), which the CI reads
  App.Run;
  App.Free;
end.
