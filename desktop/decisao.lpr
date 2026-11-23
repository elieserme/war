{ decisao.net desktop (docs/12): the app of the shop counter, offline first. }
program decisao;

{$mode objfpc}{$H+}

uses
  {$IFDEF UNIX}cthreads,{$ENDIF}
  Interfaces, SysUtils, Forms, Dialogs,
  uLibs, uConfig, uTls, uSession, fLogin, fMain;

{$R *.res}

var
  Config: TAppConfig;
  Session: TSession;
  MainForm: TMainForm;

begin
  RequireDerivedFormResource := True;
  // High DPI (docs/12 §6): the forms are designed at 96 DPI and the LCL scales them to the monitor
  Application.Scaled := True;
  Application.Title := 'decisao.net';
  Application.Initialize;
  try
    SetupNativeLibs;
    Config := TAppConfig.Create;
    SetupTls(Config.RootsFile);
  except
    on E: Exception do
    begin
      MessageDlg('decisao.net', 'O app não pôde abrir: ' + E.Message, mtError, [mbOK], 0);
      Halt(1);
    end;
  end;
  Session := TSession.Create(Config);
  try
    // The last session (online or, without network, offline); else, or without a store, the sign in
    if (Session.Resume = rrNone) or (Session.StoreId = '') then
      if not TLoginForm.Execute(Session) then
        Exit;
    Application.CreateForm(TMainForm, MainForm);
    MainForm.Session := Session;
    Application.Run;
  finally
    Session.Free;
    Config.Free;
  end;
end.
