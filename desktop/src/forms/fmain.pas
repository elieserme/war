{ The main window (docs/12 §5.1): the side menu (PDV, Ordens de serviço, Produtos e estoque, Fila de
  envio), the company, the store and the operator on top, and the state of the sync at the bottom:
  synced, items in the queue, offline (working on the data kept here) or conflicts to look at. The
  sync runs in the background from the moment the window opens (TSyncService) to the sign out. The
  PDV is a frame (fPos) that takes the function keys; the service orders and the products come in
  F12.6. }
unit fMain;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, Buttons, ComCtrls, uSession, uSyncService, fPos;

type
  TMainForm = class(TForm)
    BrandLabel: TLabel;
    CompanyLabel: TLabel;
    ContentPanel: TPanel;
    DiscardButton: TButton;
    OrdersButton: TSpeedButton;
    PageInfoLabel: TLabel;
    PageTitleLabel: TLabel;
    PosButton: TSpeedButton;
    ProductsButton: TSpeedButton;
    QueueButton: TSpeedButton;
    QueueList: TListView;
    QueuePanel: TPanel;
    QueueTools: TPanel;
    RetryButton: TButton;
    SidePanel: TPanel;
    SignOutButton: TSpeedButton;
    StatusPanel: TPanel;
    BodyPanel: TPanel;
    StoreButton: TSpeedButton;
    SyncButton: TSpeedButton;
    SyncNowButton: TButton;
    TopPanel: TPanel;
    UserButton: TSpeedButton;
    VersionLabel: TLabel;
    procedure DiscardButtonClick(Sender: TObject);
    procedure FormCreate(Sender: TObject);
    procedure FormDestroy(Sender: TObject);
    procedure FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
    procedure FormShow(Sender: TObject);
    procedure NavClick(Sender: TObject);
    procedure QueueListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
    procedure RetryButtonClick(Sender: TObject);
    procedure SignOutButtonClick(Sender: TObject);
    procedure SyncButtonClick(Sender: TObject);
    procedure SyncNowButtonClick(Sender: TObject);
  private
    FSession: TSession;
    FSync: TSyncService;
    FPage: Integer;
    FStatus: TSyncStatus;
    FIds: array of string; // the outbox id of each row of QueueList
    FPos: TPosFrame;
    procedure PosSaved(Sender: TObject);
    function SelectedId: string;
    procedure ShowPage(Index: Integer);
    procedure ShowStatus;
    procedure SyncStatus(const Status: TSyncStatus);
    procedure StartSync;
    procedure StopSync;
    procedure LoadQueue;
    procedure SignInAgain;
  public
    property Session: TSession read FSession write FSession;
    property PosFrame: TPosFrame read FPos;
  end;

const
  AppVersion = '0.1.0';

{ The line of the status bar for a state of the sync (the tests check it). }
function StatusText(const Status: TSyncStatus): string;

implementation

{$R *.lfm}

uses
  DateUtils, Dialogs, ImgList, uIcons, uSyncEngine, fLogin;

const
  PosPage = 0;
  QueuePage = 3;
  Pages: array[0..3] of record
    Title, Info: string;
  end = (
    (Title: 'PDV'; Info: ''),
    (Title: 'Ordens de serviço'; Info: 'A lista e a abertura de OS, também offline, chegam na F12.6.'),
    (Title: 'Produtos e estoque'; Info: 'A consulta de produtos e saldos chega na F12.6.'),
    (Title: 'Fila de envio'; Info: 'O que foi feito neste computador e ainda não chegou na API. Um item ' +
      'recusado fica parado com o motivo: corrija e reenvie, ou descarte.')
  );

function KindName(const Kind: string): string;
begin
  if Kind = 'sales_order' then
    Result := 'Venda'
  else if Kind = 'service_order' then
    Result := 'Ordem de serviço'
  else if Kind = 'partner' then
    Result := 'Cliente'
  else
    Result := Kind;
end;

function StatusName(const Status: string): string;
begin
  if Status = 'pending' then
    Result := 'Na fila'
  else if Status = 'conflict' then
    Result := 'Recusado'
  else
    Result := 'Enviado';
end;

{ An ISO time in UTC, as the local time of this computer. }
function LocalTime(const Iso: string; const Format: string = 'dd/mm hh:nn'): string;
var
  At: TDateTime;
begin
  Result := '';
  if Iso = '' then
    Exit;
  try
    At := UniversalTimeToLocal(ISO8601ToDate(Iso, True));
    Result := FormatDateTime(Format, At);
  except
    Result := Iso;
  end;
end;

function Plural(N: Integer; const One, Many: string): string;
begin
  if N = 1 then
    Result := '1 ' + One
  else
    Result := IntToStr(N) + ' ' + Many;
end;

function StatusText(const Status: TSyncStatus): string;
begin
  if Status.Conflicts > 0 then
    Result := Plural(Status.Conflicts, 'item recusado', 'itens recusados') + ' na fila de envio: veja o motivo'
  else if not Status.Online then
  begin
    Result := 'Offline: usando os dados guardados neste computador';
    if Status.Pending > 0 then
      Result := Result + ' (' + Plural(Status.Pending, 'item espera', 'itens esperam') + ' a conexão)';
  end
  else if Status.Pending > 0 then
    Result := 'Enviando ' + Plural(Status.Pending, 'item', 'itens') + ' da fila'
  else if Status.Error <> '' then
    Result := 'A sincronização falhou: ' + Status.Error
  else if Status.SyncedAt <> '' then
    Result := 'Sincronizado às ' + LocalTime(Status.SyncedAt, 'hh:nn')
  else
    Result := 'Sincronizando...';
end;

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
  SyncButton.OnClick := @SyncButtonClick;
  VersionLabel.Caption := 'Versão ' + AppVersion;
  FPos := TPosFrame.Create(Self);
  FPos.Parent := ContentPanel;
  FPos.Align := alClient;
  FPos.BorderSpacing.Around := 16;
  FPos.Visible := False;
  FPos.OnSaved := @PosSaved;
  KeyPreview := True;
  OnKeyDown := @FormKeyDown;
end;

procedure TMainForm.FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
begin
  // Esc and the F keys of the PDV, but not over a dialog of it (those are other forms)
  if (FPage = PosPage) and FPos.Visible and FPos.HandleKey(Key, Shift) then
    Key := 0;
end;

procedure TMainForm.PosSaved(Sender: TObject);
begin
  // The sale is in the queue: send it now if there is a connection
  if FSync <> nil then
    FSync.Wake;
end;

procedure TMainForm.FormDestroy(Sender: TObject);
begin
  StopSync;
end;

procedure TMainForm.FormShow(Sender: TObject);
begin
  CompanyLabel.Caption := FSession.CompanyName;
  StoreButton.Caption := FSession.StoreName;
  UserButton.Caption := FSession.UserName;
  FStatus := Default(TSyncStatus);
  FStatus.Online := FSession.Online;
  ShowStatus;
  ShowPage(0);
  StartSync;
end;

procedure TMainForm.StartSync;
begin
  // The tests show the window without a session open
  if (FSync <> nil) or (FSession = nil) or (FSession.Db = nil) or not FSession.SignedIn then
    Exit;
  FSync := TSyncService.Create(FSession.Config.DatabaseFile(FSession.CompanyId), FSession.Api, @SyncStatus);
end;

procedure TMainForm.StopSync;
begin
  FreeAndNil(FSync);
end;

procedure TMainForm.SyncStatus(const Status: TSyncStatus);
begin
  FStatus := Status;
  ShowStatus;
  if FPage = QueuePage then
    LoadQueue;
  if Status.SessionEnded then
  begin
    StopSync;
    MessageDlg('decisao.net', 'A sessão terminou (a senha mudou ou ela foi encerrada em outro lugar). ' +
      'Entre de novo: o que está na fila continua guardado.', mtInformation, [mbOK], 0);
    SignInAgain;
  end;
end;

procedure TMainForm.ShowStatus;
begin
  SyncButton.Caption := StatusText(FStatus);
  if FStatus.Conflicts > 0 then
    SyncButton.ImageIndex := Ord(icWarning)
  else if not FStatus.Online then
    SyncButton.ImageIndex := Ord(icOffline)
  else if FStatus.Pending > 0 then
    SyncButton.ImageIndex := Ord(icRefresh)
  else
    SyncButton.ImageIndex := Ord(icSynced);
  if FStatus.Conflicts > 0 then
    QueueButton.Caption := Format('Fila de envio (%d)', [FStatus.Conflicts + FStatus.Pending])
  else if FStatus.Pending > 0 then
    QueueButton.Caption := Format('Fila de envio (%d)', [FStatus.Pending])
  else
    QueueButton.Caption := 'Fila de envio';
end;

procedure TMainForm.ShowPage(Index: Integer);
begin
  FPage := Index;
  PageTitleLabel.Caption := Pages[Index].Title;
  PageInfoLabel.Caption := Pages[Index].Info;
  PageInfoLabel.Visible := Pages[Index].Info <> '';
  QueuePanel.Visible := Index = QueuePage;
  FPos.Visible := Index = PosPage;
  if Index = PosPage then
  begin
    FPos.Start(FSession);
    if FPos.SearchEdit.CanFocus then
      FPos.SearchEdit.SetFocus;
  end;
  if Index = QueuePage then
    LoadQueue;
end;

procedure TMainForm.LoadQueue;
var
  Engine: TSyncEngine;
  Items: TOutboxItems;
  Item: TOutboxItem;
  Row: TListItem;
  Selected: string;
begin
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  Selected := SelectedId;
  Engine := TSyncEngine.Create(FSession.Db, FSession.Api);
  try
    Items := Engine.Items;
  finally
    Engine.Free;
  end;
  QueueList.Items.BeginUpdate;
  try
    QueueList.Items.Clear;
    SetLength(FIds, Length(Items));
    for Item in Items do
    begin
      Row := QueueList.Items.Add;
      Row.Caption := StatusName(Item.Status);
      Row.SubItems.Add(KindName(Item.Kind));
      Row.SubItems.Add(LocalTime(Item.CreatedAt));
      Row.SubItems.Add(IntToStr(Item.Attempts));
      Row.SubItems.Add(StringReplace(Item.Error, LineEnding, ' · ', [rfReplaceAll]));
      FIds[Row.Index] := Item.Id;
      if Item.Id = Selected then
        Row.Selected := True;
    end;
  finally
    QueueList.Items.EndUpdate;
  end;
  QueueListSelectItem(QueueList, QueueList.Selected, QueueList.Selected <> nil);
end;

function TMainForm.SelectedId: string;
begin
  Result := '';
  if (QueueList.Selected <> nil) and (QueueList.Selected.Index <= High(FIds)) then
    Result := FIds[QueueList.Selected.Index];
end;

procedure TMainForm.QueueListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
var
  Conflict: Boolean;
begin
  Conflict := (QueueList.Selected <> nil) and (QueueList.Selected.Caption = StatusName('conflict'));
  RetryButton.Enabled := Conflict;
  DiscardButton.Enabled := Conflict;
end;

procedure TMainForm.RetryButtonClick(Sender: TObject);
var
  Engine: TSyncEngine;
begin
  if SelectedId = '' then
    Exit;
  Engine := TSyncEngine.Create(FSession.Db, FSession.Api);
  try
    Engine.Retry(SelectedId);
  finally
    Engine.Free;
  end;
  LoadQueue;
  if FSync <> nil then
    FSync.Wake;
end;

procedure TMainForm.DiscardButtonClick(Sender: TObject);
var
  Engine: TSyncEngine;
begin
  if SelectedId = '' then
    Exit;
  if MessageDlg('Descartar', 'O registro nunca chegou na API e será apagado deste computador. Descartar?',
    mtConfirmation, [mbYes, mbNo], 0) <> mrYes then
    Exit;
  Engine := TSyncEngine.Create(FSession.Db, FSession.Api);
  try
    Engine.Discard(SelectedId);
  finally
    Engine.Free;
  end;
  LoadQueue;
end;

procedure TMainForm.SyncNowButtonClick(Sender: TObject);
begin
  if FSync <> nil then
    FSync.Wake;
end;

procedure TMainForm.SyncButtonClick(Sender: TObject);
begin
  ShowPage(QueuePage);
end;

procedure TMainForm.NavClick(Sender: TObject);
begin
  ShowPage((Sender as TSpeedButton).Tag);
end;

procedure TMainForm.SignInAgain;
begin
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

procedure TMainForm.SignOutButtonClick(Sender: TObject);
begin
  // The threads use the tokens and the database of this session: they end first
  StopSync;
  FSession.SignOut;
  SignInAgain;
end;

end.
