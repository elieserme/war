{ The main window (docs/12 §5.1): the side menu (PDV, Ordens de serviço, Produtos e estoque, Fila de
  envio), the company, the store and the operator on top, and the state of the connection at the
  bottom. The screens of each item come in the next phases (F12.4 to F12.6). }
unit fMain;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, Buttons, uSession;

type
  TMainForm = class(TForm)
    BrandLabel: TLabel;
    CompanyLabel: TLabel;
    ContentPanel: TPanel;
    OrdersButton: TSpeedButton;
    PageInfoLabel: TLabel;
    PageTitleLabel: TLabel;
    PosButton: TSpeedButton;
    ProductsButton: TSpeedButton;
    QueueButton: TSpeedButton;
    SidePanel: TPanel;
    SignOutButton: TSpeedButton;
    StatusPanel: TPanel;
    BodyPanel: TPanel;
    StoreButton: TSpeedButton;
    SyncButton: TSpeedButton;
    TopPanel: TPanel;
    UserButton: TSpeedButton;
    VersionLabel: TLabel;
    procedure FormCreate(Sender: TObject);
    procedure FormShow(Sender: TObject);
    procedure NavClick(Sender: TObject);
    procedure SignOutButtonClick(Sender: TObject);
  private
    FSession: TSession;
    procedure ShowPage(Index: Integer);
    procedure ShowConnection;
  public
    property Session: TSession read FSession write FSession;
  end;

const
  AppVersion = '0.1.0';

implementation

{$R *.lfm}

uses
  ImgList, uIcons, fLogin;

const
  Pages: array[0..3] of record
    Title, Info: string;
  end = (
    (Title: 'PDV'; Info: 'A venda no balcão, com ou sem internet, chega na F12.5.'),
    (Title: 'Ordens de serviço'; Info: 'A lista e a abertura de OS, também offline, chegam na F12.6.'),
    (Title: 'Produtos e estoque'; Info: 'A consulta de produtos e saldos chega na F12.6.'),
    (Title: 'Fila de envio'; Info: 'O que foi feito offline e espera subir aparece aqui a partir da F12.4.')
  );

procedure Glyph(Button: TSpeedButton; Images: TCustomImageList; Icon: TAppIcon; Width: Integer);
begin
  Button.Images := Images;
  Button.ImageIndex := Ord(Icon);
  Button.ImageWidth := Width;
end;

procedure TMainForm.FormCreate(Sender: TObject);
begin
  Glyph(PosButton, LargeIcons, icCart, 24);
  Glyph(OrdersButton, LargeIcons, icWrench, 24);
  Glyph(ProductsButton, LargeIcons, icPackage, 24);
  Glyph(QueueButton, LargeIcons, icQueue, 24);
  Glyph(SignOutButton, LargeIcons, icSignOut, 24);
  Glyph(StoreButton, SmallIcons, icStore, 16);
  Glyph(UserButton, SmallIcons, icUser, 16);
  Glyph(SyncButton, SmallIcons, icSynced, 16);
  VersionLabel.Caption := 'Versão ' + AppVersion;
end;

procedure TMainForm.FormShow(Sender: TObject);
begin
  CompanyLabel.Caption := FSession.CompanyName;
  StoreButton.Caption := FSession.StoreName;
  UserButton.Caption := FSession.UserName;
  ShowConnection;
  ShowPage(0);
end;

procedure TMainForm.ShowConnection;
begin
  if FSession.Online then
  begin
    SyncButton.Caption := 'Online';
    SyncButton.ImageIndex := Ord(icSynced);
  end
  else
  begin
    SyncButton.Caption := 'Offline: usando os dados guardados neste computador';
    SyncButton.ImageIndex := Ord(icOffline);
  end;
end;

procedure TMainForm.ShowPage(Index: Integer);
begin
  PageTitleLabel.Caption := Pages[Index].Title;
  PageInfoLabel.Caption := Pages[Index].Info;
end;

procedure TMainForm.NavClick(Sender: TObject);
begin
  ShowPage((Sender as TSpeedButton).Tag);
end;

procedure TMainForm.SignOutButtonClick(Sender: TObject);
begin
  FSession.SignOut;
  // The sign in again, on the same window: another operator may take the register
  Hide;
  if TLoginForm.Execute(FSession) then
  begin
    FormShow(Self);
    Show;
  end
  else
    Close;
end;

end.
