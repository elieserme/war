{ The service orders of the store (docs/12 §5.1): the list kept by the sync, by code, customer,
  equipment, serial or IMEI and by status, the read-only detail of the one selected and the opening
  of a new one (F2), also offline. An order still in the queue shows its provisional code. }
unit fServiceOrders;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, ComCtrls, LCLType, uSession, uServiceOrder;

type
  TServiceOrdersFrame = class(TFrame)
    DetailMemo: TMemo;
    ListPanel: TPanel;
    NewButton: TButton;
    OrdersList: TListView;
    SearchEdit: TEdit;
    SearchPanel: TPanel;
    StatusBox: TComboBox;
    procedure NewButtonClick(Sender: TObject);
    procedure OrdersListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
    procedure SearchEditChange(Sender: TObject);
    procedure StatusBoxChange(Sender: TObject);
  private
    FSession: TSession;
    FRows: TOrderRows;
    FOnSaved: TNotifyEvent;
    function StatusFilter: string;
    procedure ShowDetail;
  public
    procedure Start(ASession: TSession);
    procedure LoadOrders;
    function HandleKey(Key: Word; Shift: TShiftState): Boolean;
    { After an order is saved (the window wakes the sync). }
    property OnSaved: TNotifyEvent read FOnSaved write FOnSaved;
  end;

const
  { The filters of StatusBox, in its order. }
  StatusFilters: array[0..9] of string = ('active', '', 'open', 'diagnosing', 'awaiting_approval', 'approved',
    'in_progress', 'awaiting_parts', 'completed', 'delivered');

implementation

{$R *.lfm}

uses
  fpjson, fServiceOrder;

procedure TServiceOrdersFrame.Start(ASession: TSession);
var
  I: Integer;
begin
  FSession := ASession;
  if StatusBox.Items.Count = 0 then
  begin
    StatusBox.Items.Add('Em aberto');
    StatusBox.Items.Add('Todas');
    for I := 2 to High(StatusFilters) do
      StatusBox.Items.Add(StatusLabel(StatusFilters[I]));
    StatusBox.ItemIndex := 0;
  end;
  NewButton.Enabled := (FSession <> nil) and FSession.Can('service_orders.create');
  LoadOrders;
end;

function TServiceOrdersFrame.StatusFilter: string;
begin
  Result := 'active';
  if (StatusBox.ItemIndex >= 0) and (StatusBox.ItemIndex <= High(StatusFilters)) then
    Result := StatusFilters[StatusBox.ItemIndex];
end;

procedure TServiceOrdersFrame.LoadOrders;
var
  R: TOrderRow;
  Row: TListItem;
  Keep: string;
begin
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  Keep := '';
  if (OrdersList.ItemIndex >= 0) and (OrdersList.ItemIndex <= High(FRows)) then
    Keep := FRows[OrdersList.ItemIndex].Id;
  FRows := FindOrders(FSession.Db, SearchEdit.Text, StatusFilter, FSession.StoreId);
  OrdersList.Items.BeginUpdate;
  try
    OrdersList.Items.Clear;
    for R in FRows do
    begin
      Row := OrdersList.Items.Add;
      if R.Pending then
        Row.Caption := R.Code + ' (na fila)'
      else
        Row.Caption := R.Code;
      Row.SubItems.Add(StatusLabel(R.Status));
      Row.SubItems.Add(PriorityLabel(R.Priority));
      Row.SubItems.Add(R.CustomerName);
      Row.SubItems.Add(R.Equipment);
      Row.SubItems.Add(R.OpenedAt);
      Row.SubItems.Add(R.PromisedAt);
      if R.Id = Keep then
        Row.Selected := True;
    end;
  finally
    OrdersList.Items.EndUpdate;
  end;
  ShowDetail;
end;

procedure TServiceOrdersFrame.ShowDetail;
var
  Order: TJSONObject;
  Lines: TStringList;
begin
  DetailMemo.Lines.Clear;
  if (OrdersList.ItemIndex < 0) or (OrdersList.ItemIndex > High(FRows)) then
  begin
    DetailMemo.Lines.Add('Escolha uma OS na lista para ver o detalhe.');
    Exit;
  end;
  Order := OrderDetail(FSession.Db, FRows[OrdersList.ItemIndex].Id);
  if Order = nil then
    Exit;
  try
    Lines := DetailLines(Order);
    try
      DetailMemo.Lines.Assign(Lines);
      DetailMemo.Lines.Add('');
      DetailMemo.Lines.Add('Diagnóstico, peças, conclusão e entrega: no sistema web, com conexão.');
    finally
      Lines.Free;
    end;
  finally
    Order.Free;
  end;
  DetailMemo.SelStart := 0;
end;

procedure TServiceOrdersFrame.OrdersListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
begin
  if Selected then
    ShowDetail;
end;

procedure TServiceOrdersFrame.SearchEditChange(Sender: TObject);
begin
  LoadOrders;
end;

procedure TServiceOrdersFrame.StatusBoxChange(Sender: TObject);
begin
  LoadOrders;
end;

procedure TServiceOrdersFrame.NewButtonClick(Sender: TObject);
var
  Saved: TSavedOrder;
begin
  if not NewButton.Enabled then
    Exit;
  if not TServiceOrderForm.Execute(FSession, Saved) then
    Exit;
  StatusBox.ItemIndex := 0;
  SearchEdit.Text := '';
  LoadOrders;
  if Assigned(FOnSaved) then
    FOnSaved(Self);
end;

function TServiceOrdersFrame.HandleKey(Key: Word; Shift: TShiftState): Boolean;
begin
  Result := True;
  case Key of
    VK_F2:
      NewButtonClick(nil);
    VK_F3:
      begin
        SearchEdit.SetFocus;
        SearchEdit.SelectAll;
      end;
  else
    Result := False;
  end;
end;

end.
