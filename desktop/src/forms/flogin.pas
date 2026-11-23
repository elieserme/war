{ The sign in (docs/12 §5.1): e-mail and password, the two-step code when the account has it, the
  company (when the user has more than one) and the store of this register. The calls to the API run
  in a worker thread, so the window does not freeze while the network answers. }
unit fLogin;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, uSession;

type
  TLoginStep = (lsCredentials, lsMfa, lsCompany, lsStore);

  TLoginForm = class(TForm)
    CompanyButton: TButton;
    CompanyLabel: TLabel;
    CompanyList: TListBox;
    CompanyPanel: TPanel;
    CredentialsPanel: TPanel;
    EmailEdit: TEdit;
    EmailLabel: TLabel;
    ErrorLabel: TLabel;
    FooterPanel: TPanel;
    HeaderPanel: TPanel;
    MfaButton: TButton;
    MfaEdit: TEdit;
    MfaLabel: TLabel;
    MfaPanel: TPanel;
    PasswordEdit: TEdit;
    PasswordLabel: TLabel;
    ServerLabel: TLabel;
    SignInButton: TButton;
    StoreButton: TButton;
    StoreLabel: TLabel;
    StoreList: TListBox;
    StorePanel: TPanel;
    SubtitleLabel: TLabel;
    TitleLabel: TLabel;
    procedure CompanyButtonClick(Sender: TObject);
    procedure FormCreate(Sender: TObject);
    procedure FormShow(Sender: TObject);
    procedure MfaButtonClick(Sender: TObject);
    procedure ServerLabelClick(Sender: TObject);
    procedure SignInButtonClick(Sender: TObject);
    procedure StoreButtonClick(Sender: TObject);
  private
    FSession: TSession;
    FBusy: Boolean;
    FWork: TThreadMethod;
    FAfter: TThreadMethod;
    FError: string;
    FSignInResult: TSignInResult;
    FCompanyId: string;
    procedure ShowStep(Step: TLoginStep);
    procedure Run(Work, After: TThreadMethod);
    procedure WorkDone(Sender: TObject);
    procedure RunWork;
    procedure DoSignIn;
    procedure AfterSignIn;
    procedure DoMfa;
    procedure AfterAuthenticated;
    procedure DoCompany;
    procedure DoStores;
    procedure AfterStores;
    procedure ShowServer;
  public
    property Session: TSession read FSession write FSession;
    { Shows the sign in; True when the operator entered (with a store). }
    class function Execute(ASession: TSession): Boolean;
  end;

implementation

{$R *.lfm}

uses
  Dialogs, uApi;

class function TLoginForm.Execute(ASession: TSession): Boolean;
var
  Form: TLoginForm;
begin
  Form := TLoginForm.Create(nil);
  try
    Form.FSession := ASession;
    Result := Form.ShowModal = mrOk;
  finally
    Form.Free;
  end;
end;

procedure TLoginForm.FormCreate(Sender: TObject);
begin
  ErrorLabel.Caption := '';
end;

procedure TLoginForm.FormShow(Sender: TObject);
begin
  ShowServer;
  ShowStep(lsCredentials);
end;

procedure TLoginForm.ShowServer;
begin
  ServerLabel.Caption := 'Servidor: ' + FSession.Config.ApiUrl + ' (alterar)';
end;

procedure TLoginForm.ShowStep(Step: TLoginStep);
begin
  CredentialsPanel.Visible := Step = lsCredentials;
  MfaPanel.Visible := Step = lsMfa;
  CompanyPanel.Visible := Step = lsCompany;
  StorePanel.Visible := Step = lsStore;
  case Step of
    lsCredentials:
      begin
        TitleLabel.Caption := 'Entrar';
        SubtitleLabel.Caption := 'Acesse a sua empresa no decisao.net';
        if EmailEdit.CanFocus then
          EmailEdit.SetFocus;
      end;
    lsMfa:
      begin
        TitleLabel.Caption := 'Verificação em duas etapas';
        SubtitleLabel.Caption := '';
        MfaEdit.Text := '';
        if MfaEdit.CanFocus then
          MfaEdit.SetFocus;
      end;
    lsCompany:
      begin
        TitleLabel.Caption := 'Escolha a empresa';
        SubtitleLabel.Caption := FSession.UserName;
      end;
    lsStore:
      begin
        TitleLabel.Caption := 'Escolha a loja';
        SubtitleLabel.Caption := FSession.CompanyName;
      end;
  end;
end;

procedure TLoginForm.Run(Work, After: TThreadMethod);
begin
  if FBusy then
    Exit;
  FBusy := True;
  FError := '';
  ErrorLabel.Caption := '';
  FWork := Work;
  FAfter := After;
  Screen.Cursor := crHourGlass;
  Enabled := False;
  TThread.ExecuteInThread(@RunWork, @WorkDone);
end;

procedure TLoginForm.RunWork;
begin
  try
    FWork();
  except
    on E: EApiError do
      if E.Code = 'invalid_credentials' then
        FError := 'E-mail ou senha incorretos.'
      else
        FError := E.Message;
    on E: ENetworkError do
      FError := 'Sem conexão com o servidor. Confira a internet e tente de novo.';
    on E: Exception do
      FError := E.Message;
  end;
end;

procedure TLoginForm.WorkDone(Sender: TObject);
begin
  FBusy := False;
  Enabled := True;
  Screen.Cursor := crDefault;
  if FError <> '' then
    ErrorLabel.Caption := FError
  else if Assigned(FAfter) then
    FAfter();
end;

procedure TLoginForm.SignInButtonClick(Sender: TObject);
begin
  if (Trim(EmailEdit.Text) = '') or (PasswordEdit.Text = '') then
  begin
    ErrorLabel.Caption := 'Informe o e-mail e a senha.';
    Exit;
  end;
  Run(@DoSignIn, @AfterSignIn);
end;

procedure TLoginForm.DoSignIn;
begin
  FSignInResult := FSession.SignIn(EmailEdit.Text, PasswordEdit.Text);
end;

procedure TLoginForm.AfterSignIn;
begin
  PasswordEdit.Text := '';
  if FSignInResult = srMfaRequired then
    ShowStep(lsMfa)
  else
    AfterAuthenticated;
end;

procedure TLoginForm.MfaButtonClick(Sender: TObject);
begin
  if Trim(MfaEdit.Text) = '' then
  begin
    ErrorLabel.Caption := 'Informe o código.';
    Exit;
  end;
  Run(@DoMfa, @AfterAuthenticated);
end;

procedure TLoginForm.DoMfa;
begin
  FSession.VerifyMfa(MfaEdit.Text);
end;

procedure TLoginForm.AfterAuthenticated;
var
  Companies: TStringList;
  I: Integer;
begin
  Companies := FSession.Companies;
  try
    if Companies.Count > 1 then
    begin
      CompanyList.Items.Clear;
      for I := 0 to Companies.Count - 1 do
      begin
        CompanyList.Items.AddObject(Companies.ValueFromIndex[I], nil);
        if Companies.Names[I] = FSession.CompanyId then
          CompanyList.ItemIndex := I;
      end;
      CompanyList.Tag := PtrInt(Companies);
      Companies := nil; // kept in the list until a choice
      ShowStep(lsCompany);
      Exit;
    end;
  finally
    Companies.Free;
  end;
  Run(@DoStores, @AfterStores);
end;

procedure TLoginForm.CompanyButtonClick(Sender: TObject);
var
  Companies: TStringList;
begin
  if CompanyList.ItemIndex < 0 then
  begin
    ErrorLabel.Caption := 'Escolha a empresa.';
    Exit;
  end;
  Companies := TStringList(CompanyList.Tag);
  FCompanyId := Companies.Names[CompanyList.ItemIndex];
  Run(@DoCompany, @AfterStores);
end;

procedure TLoginForm.DoCompany;
begin
  FSession.SwitchCompany(FCompanyId);
  DoStores;
end;

procedure TLoginForm.DoStores;
begin
  FSession.LoadStores;
end;

procedure TLoginForm.AfterStores;
var
  I: Integer;
begin
  if CompanyList.Tag <> 0 then
  begin
    TStringList(CompanyList.Tag).Free;
    CompanyList.Tag := 0;
  end;
  if Length(FSession.Stores) = 0 then
  begin
    ErrorLabel.Caption := 'Você não tem acesso a nenhuma loja desta empresa.';
    ShowStep(lsCredentials);
    Exit;
  end;
  if Length(FSession.Stores) = 1 then
  begin
    FSession.SelectStore(FSession.Stores[0].Id);
    ModalResult := mrOk;
    Exit;
  end;
  StoreList.Items.Clear;
  for I := 0 to High(FSession.Stores) do
  begin
    StoreList.Items.Add(FSession.Stores[I].Name);
    if FSession.Stores[I].Id = FSession.StoreId then
      StoreList.ItemIndex := I;
  end;
  ShowStep(lsStore);
end;

procedure TLoginForm.StoreButtonClick(Sender: TObject);
begin
  if StoreList.ItemIndex < 0 then
  begin
    ErrorLabel.Caption := 'Escolha a loja.';
    Exit;
  end;
  FSession.SelectStore(FSession.Stores[StoreList.ItemIndex].Id);
  ModalResult := mrOk;
end;

procedure TLoginForm.ServerLabelClick(Sender: TObject);
var
  Url: string;
begin
  if FBusy then
    Exit;
  Url := FSession.Config.ApiUrl;
  if InputQuery('Servidor', 'Endereço da API (com /v1):', Url) and (Trim(Url) <> '') then
  begin
    FSession.Config.ApiUrl := Url;
    FSession.Api.BaseUrl := FSession.Config.ApiUrl;
    ShowServer;
  end;
end;

end.
