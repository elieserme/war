{ The products and their stock (docs/12 §5.1), from what the sync kept, so it answers offline: the
  search by name, SKU or barcode and by category, the price now (with the promotion), and the
  balance of the one selected in each warehouse (quantity, reserved and available). }
unit fProducts;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, ComCtrls, LCLType, uSession, uSale;

type
  TProductsFrame = class(TFrame)
    CategoryBox: TComboBox;
    ProductsList: TListView;
    SearchEdit: TEdit;
    SearchPanel: TPanel;
    StockLabel: TLabel;
    StockList: TListView;
    StockPanel: TPanel;
    procedure CategoryBoxChange(Sender: TObject);
    procedure ProductsListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
    procedure SearchEditChange(Sender: TObject);
  private
    FSession: TSession;
    FProducts: TProductInfos;
    FCategories: TCategoryInfos;
    procedure LoadProducts;
    procedure ShowStock;
  public
    procedure Start(ASession: TSession);
    function HandleKey(Key: Word; Shift: TShiftState): Boolean;
  end;

implementation

{$R *.lfm}

uses
  uSaleMath, uServiceOrder;

procedure TProductsFrame.Start(ASession: TSession);
var
  C: TCategoryInfo;
begin
  FSession := ASession;
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  if CategoryBox.Items.Count = 0 then
  begin
    FCategories := Categories(FSession.Db);
    CategoryBox.Items.Add('Todas as categorias');
    for C in FCategories do
      CategoryBox.Items.Add(C.Name);
    CategoryBox.ItemIndex := 0;
  end;
  LoadProducts;
end;

procedure TProductsFrame.LoadProducts;
var
  Category: string;
  P: TProductInfo;
  Row: TListItem;
begin
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  Category := '';
  if (CategoryBox.ItemIndex > 0) and (CategoryBox.ItemIndex <= Length(FCategories)) then
    Category := FCategories[CategoryBox.ItemIndex - 1].Id;
  FProducts := FindProducts(FSession.Db, Trim(SearchEdit.Text), Category, FSession.StoreId, 300);
  ProductsList.Items.BeginUpdate;
  try
    ProductsList.Items.Clear;
    for P in FProducts do
    begin
      Row := ProductsList.Items.Add;
      Row.Caption := P.Name;
      Row.SubItems.Add(P.Sku);
      Row.SubItems.Add(P.Barcode);
      if P.Promo then
        Row.SubItems.Add(FormatMoney(P.Price) + ' (promoção)')
      else
        Row.SubItems.Add(FormatMoney(P.Price));
      if P.ControlsStock then
        Row.SubItems.Add(FormatQuantity(P.Available))
      else
        Row.SubItems.Add('—');
    end;
  finally
    ProductsList.Items.EndUpdate;
  end;
  if ProductsList.Items.Count > 0 then
    ProductsList.ItemIndex := 0;
  ShowStock;
end;

procedure TProductsFrame.ShowStock;
var
  Rows: TStockRows;
  R: TStockRow;
  Row: TListItem;
  P: TProductInfo;
begin
  StockList.Items.BeginUpdate;
  try
    StockList.Items.Clear;
    if (ProductsList.ItemIndex < 0) or (ProductsList.ItemIndex > High(FProducts)) then
    begin
      StockLabel.Caption := 'Saldo por depósito';
      Exit;
    end;
    P := FProducts[ProductsList.ItemIndex];
    if not P.ControlsStock then
    begin
      StockLabel.Caption := P.Name + ': não controla estoque';
      Exit;
    end;
    StockLabel.Caption := 'Saldo por depósito: ' + P.Name;
    Rows := StockOf(FSession.Db, P.Id);
    for R in Rows do
    begin
      Row := StockList.Items.Add;
      Row.Caption := R.Warehouse;
      Row.SubItems.Add(R.Quantity);
      Row.SubItems.Add(R.Reserved);
      Row.SubItems.Add(R.Available);
    end;
  finally
    StockList.Items.EndUpdate;
  end;
end;

procedure TProductsFrame.ProductsListSelectItem(Sender: TObject; Item: TListItem; Selected: Boolean);
begin
  if Selected then
    ShowStock;
end;

procedure TProductsFrame.SearchEditChange(Sender: TObject);
begin
  LoadProducts;
end;

procedure TProductsFrame.CategoryBoxChange(Sender: TObject);
begin
  LoadProducts;
end;

function TProductsFrame.HandleKey(Key: Word; Shift: TShiftState): Boolean;
begin
  Result := Key = VK_F3;
  if Result then
  begin
    SearchEdit.SetFocus;
    SearchEdit.SelectAll;
  end;
end;

end.
