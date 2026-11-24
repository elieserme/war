{ The customer of a sale at the PDV (F4): by name or document, from the partners kept here, so it
  works offline. Enter picks the one selected; "Sem cliente" leaves the sale without one. }
unit fCustomer;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, LCLType, uDb, uSale;

type
  TCustomerForm = class(TForm)
    BottomPanel: TPanel;
    CancelButton: TButton;
    ClearButton: TButton;
    OkButton: TButton;
    ResultsList: TListBox;
    SearchEdit: TEdit;
    SearchLabel: TLabel;
    procedure ClearButtonClick(Sender: TObject);
    procedure OkButtonClick(Sender: TObject);
    procedure ResultsListDblClick(Sender: TObject);
    procedure SearchEditChange(Sender: TObject);
    procedure SearchEditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
  private
    FDb: TLocalDb;
    FFound: TCustomerInfos;
    FChosen: TCustomerInfo;
  public
    { True when the customer changed (Customer.Id '' is no customer). }
    class function Execute(Db: TLocalDb; var Customer: TCustomerInfo): Boolean;
  end;

implementation

{$R *.lfm}

class function TCustomerForm.Execute(Db: TLocalDb; var Customer: TCustomerInfo): Boolean;
var
  Form: TCustomerForm;
begin
  Form := TCustomerForm.Create(nil);
  try
    Form.FDb := Db;
    Form.SearchEditChange(nil);
    Result := Form.ShowModal = mrOk;
    if Result then
      Customer := Form.FChosen;
  finally
    Form.Free;
  end;
end;

procedure TCustomerForm.SearchEditChange(Sender: TObject);
var
  C: TCustomerInfo;
begin
  FFound := FindCustomers(FDb, SearchEdit.Text);
  ResultsList.Items.BeginUpdate;
  try
    ResultsList.Items.Clear;
    for C in FFound do
      if C.Document <> '' then
        ResultsList.Items.Add(C.Name + '  ·  ' + C.Document)
      else
        ResultsList.Items.Add(C.Name);
  finally
    ResultsList.Items.EndUpdate;
  end;
  if ResultsList.Items.Count > 0 then
    ResultsList.ItemIndex := 0;
  OkButton.Enabled := ResultsList.Items.Count > 0;
end;

procedure TCustomerForm.SearchEditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
begin
  case Key of
    VK_DOWN:
      if ResultsList.ItemIndex < ResultsList.Items.Count - 1 then
        ResultsList.ItemIndex := ResultsList.ItemIndex + 1;
    VK_UP:
      if ResultsList.ItemIndex > 0 then
        ResultsList.ItemIndex := ResultsList.ItemIndex - 1;
    VK_RETURN:
      OkButtonClick(Sender);
  else
    Exit;
  end;
  Key := 0;
end;

procedure TCustomerForm.OkButtonClick(Sender: TObject);
begin
  if (ResultsList.ItemIndex < 0) or (ResultsList.ItemIndex > High(FFound)) then
    Exit;
  FChosen := FFound[ResultsList.ItemIndex];
  ModalResult := mrOk;
end;

procedure TCustomerForm.ResultsListDblClick(Sender: TObject);
begin
  OkButtonClick(Sender);
end;

procedure TCustomerForm.ClearButtonClick(Sender: TObject);
begin
  FChosen := Default(TCustomerInfo);
  ModalResult := mrOk;
end;

end.
