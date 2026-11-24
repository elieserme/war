{ The payment of a sale at the PDV (docs/12 §5.1): one or more methods until the total is paid; on
  a method that gives change (cash), what the customer handed over and the change; the
  installments of a card. Enter adds the payment typed, and once nothing is left, ends the sale. }
unit fPayment;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, ComCtrls, Spin, LCLType, uSale;

type
  TPaymentForm = class(TForm)
    AddButton: TButton;
    AmountEdit: TEdit;
    AmountLabel: TLabel;
    BottomPanel: TPanel;
    CancelButton: TButton;
    ChangeLabel: TLabel;
    EntryPanel: TPanel;
    ErrorLabel: TLabel;
    FinishButton: TButton;
    InstallmentsEdit: TSpinEdit;
    InstallmentsLabel: TLabel;
    MethodsLabel: TLabel;
    MethodsList: TListBox;
    MethodsPanel: TPanel;
    PaymentsList: TListView;
    ReceivedEdit: TEdit;
    ReceivedLabel: TLabel;
    RemainingLabel: TLabel;
    RemoveButton: TButton;
    TopPanel: TPanel;
    TotalLabel: TLabel;
    procedure AddButtonClick(Sender: TObject);
    procedure EditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
    procedure FinishButtonClick(Sender: TObject);
    procedure FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
    procedure FormShow(Sender: TObject);
    procedure MethodsListSelectionChange(Sender: TObject; User: Boolean);
    procedure RemoveButtonClick(Sender: TObject);
  private
    FDraft: TSaleDraft;
    FMethods: TPaymentMethods;
    function Method: TPaymentMethod;
    procedure Refresh;
  public
    procedure Prepare(Draft: TSaleDraft; const Methods: TPaymentMethods);
    { True when the sale was paid in full (its payments are in the draft). }
    class function Execute(Draft: TSaleDraft; const Methods: TPaymentMethods): Boolean;
  end;

implementation

{$R *.lfm}

uses
  uSaleMath;

class function TPaymentForm.Execute(Draft: TSaleDraft; const Methods: TPaymentMethods): Boolean;
var
  Form: TPaymentForm;
begin
  Form := TPaymentForm.Create(nil);
  try
    Form.Prepare(Draft, Methods);
    Result := Form.ShowModal = mrOk;
    // Given up: the sale goes back to the cart without the payments typed
    if not Result then
      Draft.ClearPayments;
  finally
    Form.Free;
  end;
end;

procedure TPaymentForm.Prepare(Draft: TSaleDraft; const Methods: TPaymentMethods);
begin
  FDraft := Draft;
  FMethods := Methods;
end;

procedure TPaymentForm.FormShow(Sender: TObject);
var
  M: TPaymentMethod;
begin
  MethodsList.Items.Clear;
  for M in FMethods do
    MethodsList.Items.Add(Format('%d  %s', [MethodsList.Items.Count + 1, M.Name]));
  if MethodsList.Items.Count > 0 then
    MethodsList.ItemIndex := 0;
  TotalLabel.Caption := 'Total ' + FormatMoney(FDraft.Totals.Total);
  Refresh;
  MethodsListSelectionChange(nil, False);
  AmountEdit.SetFocus;
end;

function TPaymentForm.Method: TPaymentMethod;
begin
  Result := Default(TPaymentMethod);
  if (MethodsList.ItemIndex >= 0) and (MethodsList.ItemIndex <= High(FMethods)) then
    Result := FMethods[MethodsList.ItemIndex];
end;

procedure TPaymentForm.MethodsListSelectionChange(Sender: TObject; User: Boolean);
var
  M: TPaymentMethod;
begin
  M := Method;
  ReceivedEdit.Enabled := M.AllowsChange;
  ReceivedLabel.Enabled := M.AllowsChange;
  if not M.AllowsChange then
    ReceivedEdit.Text := '';
  InstallmentsEdit.MaxValue := M.MaxInstallments;
  if InstallmentsEdit.MaxValue < 1 then
    InstallmentsEdit.MaxValue := 1;
  InstallmentsEdit.Value := 1;
  InstallmentsEdit.Enabled := M.MaxInstallments > 1;
  InstallmentsLabel.Enabled := InstallmentsEdit.Enabled;
end;

procedure TPaymentForm.Refresh;
var
  I: Integer;
  P: TSalePayment;
  Row: TListItem;
begin
  PaymentsList.Items.BeginUpdate;
  try
    PaymentsList.Items.Clear;
    for I := 0 to FDraft.PaymentCount - 1 do
    begin
      P := FDraft.Payments[I];
      Row := PaymentsList.Items.Add;
      if P.Installments > 1 then
        Row.Caption := Format('%s %dx', [P.MethodName, P.Installments])
      else
        Row.Caption := P.MethodName;
      Row.SubItems.Add(FormatMoney(P.Amount));
      if P.Received > 0 then
        Row.SubItems.Add(FormatMoney(P.Received))
      else
        Row.SubItems.Add('');
    end;
  finally
    PaymentsList.Items.EndUpdate;
  end;
  RemainingLabel.Caption := 'Falta ' + FormatMoney(FDraft.Remaining);
  if FDraft.Change > 0 then
    ChangeLabel.Caption := 'Troco ' + FormatMoney(FDraft.Change)
  else
    ChangeLabel.Caption := '';
  if FDraft.Remaining > 0 then
    AmountEdit.Text := FormatMoney(FDraft.Remaining, False)
  else
    AmountEdit.Text := '';
  ReceivedEdit.Text := '';
  FinishButton.Enabled := (FDraft.Remaining = 0) and (FDraft.PaymentCount > 0);
  RemoveButton.Enabled := FDraft.PaymentCount > 0;
  AddButton.Enabled := FDraft.Remaining > 0;
end;

procedure TPaymentForm.AddButtonClick(Sender: TObject);
var
  M: TPaymentMethod;
  Amount, Received: TMoney;
begin
  ErrorLabel.Caption := '';
  M := Method;
  if M.Id = '' then
  begin
    ErrorLabel.Caption := 'Escolha a forma de pagamento.';
    Exit;
  end;
  try
    Amount := ParseMoney(AmountEdit.Text);
    Received := ParseMoney(ReceivedEdit.Text);
  except
    on EConvertError do
    begin
      ErrorLabel.Caption := 'Digite um valor, como 25,90.';
      Exit;
    end;
  end;
  // In cash, what was handed over pays the rest and gives the change
  if M.AllowsChange and (Amount > FDraft.Remaining) and (Received = 0) then
  begin
    Received := Amount;
    Amount := FDraft.Remaining;
  end;
  if Amount <= 0 then
  begin
    ErrorLabel.Caption := 'O valor deve ser maior que zero.';
    Exit;
  end;
  if Amount > FDraft.Remaining then
  begin
    ErrorLabel.Caption := 'O valor passa do que falta pagar (' + FormatMoney(FDraft.Remaining) + ').';
    Exit;
  end;
  if (Received > 0) and (Received < Amount) then
  begin
    ErrorLabel.Caption := 'O recebido é menor que o valor.';
    Exit;
  end;
  FDraft.AddPayment(M, Amount, Received, InstallmentsEdit.Value);
  Refresh;
  if FinishButton.Enabled then
    FinishButton.SetFocus
  else
    AmountEdit.SetFocus;
end;

procedure TPaymentForm.RemoveButtonClick(Sender: TObject);
begin
  if PaymentsList.Selected <> nil then
    FDraft.RemovePayment(PaymentsList.Selected.Index)
  else if FDraft.PaymentCount > 0 then
    FDraft.RemovePayment(FDraft.PaymentCount - 1);
  Refresh;
end;

procedure TPaymentForm.FinishButtonClick(Sender: TObject);
begin
  if FDraft.Remaining = 0 then
    ModalResult := mrOk;
end;

procedure TPaymentForm.EditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
begin
  if Key = VK_RETURN then
  begin
    Key := 0;
    if FDraft.Remaining > 0 then
      AddButtonClick(Sender)
    else
      FinishButtonClick(Sender);
  end;
end;

procedure TPaymentForm.FormKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
var
  Index: Integer;
begin
  // 1 to 9 pick the method, as numbered in the list (with Alt, so a value can still be typed)
  if (ssAlt in Shift) and (Key >= VK_1) and (Key <= VK_9) then
  begin
    Index := Key - VK_1;
    if Index < MethodsList.Items.Count then
      MethodsList.ItemIndex := Index;
    Key := 0;
  end
  else if Key = VK_ESCAPE then
  begin
    Key := 0;
    ModalResult := mrCancel;
  end;
end;

end.
