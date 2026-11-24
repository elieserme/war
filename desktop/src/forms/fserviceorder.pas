{ The opening of a service order at the counter (docs/12 §4.3), online or not: a customer kept here
  (F4) or a new one, the phone, the priority, the promised date, the issue and the equipments, one
  per line of the grid. Saving queues the order (and the new customer before it) and prints the
  intake receipt. }
unit fServiceOrder;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, Grids, LCLType, uSession, uServiceOrder;

type
  TServiceOrderForm = class(TForm)
    BottomPanel: TPanel;
    CancelButton: TButton;
    ChooseButton: TButton;
    ContactEdit: TEdit;
    ContactLabel: TLabel;
    CustomerBox: TGroupBox;
    CustomerLabel: TLabel;
    DocumentEdit: TEdit;
    DocumentLabel: TLabel;
    EquipmentsGrid: TStringGrid;
    EquipmentsLabel: TLabel;
    ErrorLabel: TLabel;
    IssueLabel: TLabel;
    IssueMemo: TMemo;
    KnownRadio: TRadioButton;
    NameEdit: TEdit;
    NameLabel: TLabel;
    NewRadio: TRadioButton;
    OrderBox: TGroupBox;
    PhoneEdit: TEdit;
    PhoneLabel: TLabel;
    PriorityBox: TComboBox;
    PriorityLabel: TLabel;
    PromisedEdit: TEdit;
    PromisedLabel: TLabel;
    SaveButton: TButton;
    procedure ChooseButtonClick(Sender: TObject);
    procedure FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
    procedure FormShow(Sender: TObject);
    procedure RadioChange(Sender: TObject);
    procedure SaveButtonClick(Sender: TObject);
  private
    FSession: TSession;
    FCustomerId, FCustomerName: string;
    FSaved: TSavedOrder;
    function Draft(out Problem: string): TServiceOrderDraft;
    procedure PrintIntake(const D: TServiceOrderDraft);
  public
    { True when an order was saved (its code in Saved). }
    class function Execute(ASession: TSession; out Saved: TSavedOrder): Boolean;
    property Session: TSession read FSession write FSession;
  end;

const
  Priorities: array[0..3] of string = ('low', 'normal', 'high', 'urgent');

{ "25/11/2026 18:00", "25/11/2026" (end of the day) or '' -> 0. Raises EConvertError. }
function ParsePromised(const Text: string): TDateTime;

implementation

{$R *.lfm}

uses
  Dialogs, DateUtils, uSale, uReceipt, fCustomer;

function ParsePromised(const Text: string): TDateTime;
var
  Settings: TFormatSettings;
  S: string;
begin
  S := Trim(Text);
  if S = '' then
    Exit(0);
  Settings := DefaultFormatSettings;
  Settings.DateSeparator := '/';
  Settings.ShortDateFormat := 'dd/mm/yyyy';
  Settings.TimeSeparator := ':';
  Settings.ShortTimeFormat := 'hh:nn';
  if Pos(':', S) > 0 then
    Result := StrToDateTime(S, Settings)
  else
    Result := StrToDate(S, Settings) + EncodeTime(18, 0, 0, 0);
end;

class function TServiceOrderForm.Execute(ASession: TSession; out Saved: TSavedOrder): Boolean;
var
  Form: TServiceOrderForm;
begin
  Saved := Default(TSavedOrder);
  Form := TServiceOrderForm.Create(nil);
  try
    Form.FSession := ASession;
    Result := Form.ShowModal = mrOk;
    if Result then
      Saved := Form.FSaved;
  finally
    Form.Free;
  end;
end;

procedure TServiceOrderForm.FormShow(Sender: TObject);
var
  P: string;
begin
  PriorityBox.Items.Clear;
  for P in Priorities do
    PriorityBox.Items.Add(uServiceOrder.PriorityLabel(P));
  PriorityBox.ItemIndex := 1;
  EquipmentsGrid.Cells[0, 0] := 'Tipo *';
  EquipmentsGrid.Cells[1, 0] := 'Marca';
  EquipmentsGrid.Cells[2, 0] := 'Modelo';
  EquipmentsGrid.Cells[3, 0] := 'Nº de série';
  EquipmentsGrid.Cells[4, 0] := 'IMEI';
  EquipmentsGrid.Cells[5, 0] := 'Acessórios';
  EquipmentsGrid.Cells[6, 0] := 'Estado';
  RadioChange(nil);
end;

procedure TServiceOrderForm.RadioChange(Sender: TObject);
begin
  ChooseButton.Enabled := KnownRadio.Checked;
  NameEdit.Enabled := NewRadio.Checked;
  DocumentEdit.Enabled := NewRadio.Checked;
  PhoneEdit.Enabled := NewRadio.Checked;
  NameLabel.Enabled := NewRadio.Checked;
  DocumentLabel.Enabled := NewRadio.Checked;
  PhoneLabel.Enabled := NewRadio.Checked;
end;

procedure TServiceOrderForm.ChooseButtonClick(Sender: TObject);
var
  Customer: TCustomerInfo;
begin
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  Customer := Default(TCustomerInfo);
  Customer.Id := FCustomerId;
  if TCustomerForm.Execute(FSession.Db, Customer) then
  begin
    KnownRadio.Checked := True;
    FCustomerId := Customer.Id;
    FCustomerName := Customer.Name;
    if FCustomerId = '' then
      CustomerLabel.Caption := 'Nenhum cliente escolhido'
    else
      CustomerLabel.Caption := Customer.Name;
  end;
end;

function TServiceOrderForm.Draft(out Problem: string): TServiceOrderDraft;
var
  Row, N: Integer;
begin
  Problem := '';
  Result := Default(TServiceOrderDraft);
  if KnownRadio.Checked then
  begin
    Result.CustomerId := FCustomerId;
    Result.CustomerName := FCustomerName;
  end
  else
  begin
    Result.NewCustomer.Name := Trim(NameEdit.Text);
    Result.NewCustomer.Document := Trim(DocumentEdit.Text);
    Result.NewCustomer.Phone := Trim(PhoneEdit.Text);
  end;
  Result.ContactPhone := Trim(ContactEdit.Text);
  if (Result.ContactPhone = '') and NewRadio.Checked then
    Result.ContactPhone := Result.NewCustomer.Phone;
  Result.ReportedIssue := Trim(IssueMemo.Text);
  if PriorityBox.ItemIndex >= 0 then
    Result.Priority := Priorities[PriorityBox.ItemIndex];
  try
    Result.PromisedAt := ParsePromised(PromisedEdit.Text);
  except
    on EConvertError do
      Problem := 'Digite o prazo como 25/11/2026 ou 25/11/2026 18:00.';
  end;
  N := 0;
  for Row := 1 to EquipmentsGrid.RowCount - 1 do
  begin
    // A line left empty is not an equipment
    if Trim(EquipmentsGrid.Rows[Row].Text) = '' then
      Continue;
    SetLength(Result.Equipments, N + 1);
    Result.Equipments[N].EquipmentType := Trim(EquipmentsGrid.Cells[0, Row]);
    Result.Equipments[N].Brand := Trim(EquipmentsGrid.Cells[1, Row]);
    Result.Equipments[N].Model := Trim(EquipmentsGrid.Cells[2, Row]);
    Result.Equipments[N].SerialNumber := Trim(EquipmentsGrid.Cells[3, Row]);
    Result.Equipments[N].Imei := Trim(EquipmentsGrid.Cells[4, Row]);
    Result.Equipments[N].Accessories := Trim(EquipmentsGrid.Cells[5, Row]);
    Result.Equipments[N].Condition := Trim(EquipmentsGrid.Cells[6, Row]);
    Inc(N);
  end;
  if Problem = '' then
    Problem := CheckOrder(Result);
end;

procedure TServiceOrderForm.SaveButtonClick(Sender: TObject);
var
  D: TServiceOrderDraft;
  Problem: string;
begin
  D := Draft(Problem);
  ErrorLabel.Caption := Problem;
  if Problem <> '' then
    Exit;
  try
    FSaved := SaveServiceOrder(FSession.Db, D, FSession.StoreId, FSession.Config.Station);
  except
    on E: Exception do
    begin
      ErrorLabel.Caption := 'A OS não foi gravada: ' + E.Message;
      Exit;
    end;
  end;
  PrintIntake(D);
  ModalResult := mrOk;
end;

procedure TServiceOrderForm.PrintIntake(const D: TServiceOrderDraft);
var
  Lines: TStringList;
begin
  Lines := IntakeLines(FSession.CompanyName, FSession.StoreName, FSaved.Code, True, Now, D);
  try
    try
      PrintReceipt(Lines, FSession.Config.ReceiptPrinter);
    except
      // The order is saved: a printer off does not undo it
      on E: Exception do
        MessageDlg('Comprovante', 'A OS ' + FSaved.Code + ' foi gravada, mas o comprovante não saiu: ' + E.Message,
          mtWarning, [mbOK], 0);
    end;
  finally
    Lines.Free;
  end;
end;

procedure TServiceOrderForm.FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
begin
  if Key = VK_F4 then
  begin
    Key := 0;
    ChooseButtonClick(nil);
  end
  else if (Key = VK_RETURN) and (ssCtrl in Shift) then
  begin
    Key := 0;
    SaveButtonClick(nil);
  end;
end;

end.
