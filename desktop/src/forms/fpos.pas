{ The PDV (docs/12 §5.1): the search by name, SKU and barcode (a reader types the code and Enter),
  the products by category, the cart, the customer, the discount and the payment; F2 search, F3
  quantity, F4 customer, F6 discount, F9 pay, Del remove, Esc cancel, as in the PDV of the frontend.
  It works on the data kept here, so it sells offline; the sale needs the cash of the operator open
  in the store (opened online and brought by the sync), and once paid it is saved, queued and the
  receipt printed. }
unit fPos;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, Forms, Controls, StdCtrls, ExtCtrls, ComCtrls, LCLType, uSession, uSale;

type
  TPosFrame = class(TFrame)
    CartList: TListView;
    CartPanel: TPanel;
    CashButton: TButton;
    CashLabel: TLabel;
    CatalogPanel: TPanel;
    CategoryBox: TComboBox;
    CustomerButton: TButton;
    DiscountButton: TButton;
    DiscountLabel: TLabel;
    ActionsPanel: TPanel;
    CancelButton: TButton;
    PayButton: TButton;
    ProductsList: TListView;
    QuantityButton: TButton;
    RemoveButton: TButton;
    SearchEdit: TEdit;
    SearchPanel: TPanel;
    SubtotalLabel: TLabel;
    TotalLabel: TLabel;
    TotalsPanel: TPanel;
    procedure CancelButtonClick(Sender: TObject);
    procedure CartListDblClick(Sender: TObject);
    procedure CashButtonClick(Sender: TObject);
    procedure CategoryBoxChange(Sender: TObject);
    procedure CustomerButtonClick(Sender: TObject);
    procedure DiscountButtonClick(Sender: TObject);
    procedure PayButtonClick(Sender: TObject);
    procedure ProductsListDblClick(Sender: TObject);
    procedure ProductsListKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
    procedure QuantityButtonClick(Sender: TObject);
    procedure RemoveButtonClick(Sender: TObject);
    procedure SearchEditChange(Sender: TObject);
    procedure SearchEditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
  private
    FSession: TSession;
    FDraft: TSaleDraft;
    FProducts: TProductInfos;
    FCategories: TCategoryInfos;
    FCash: string;
    FOnSaved: TNotifyEvent;
    procedure LoadProducts;
    procedure ShowCart;
    procedure ShowCash;
    procedure AddProduct(const Product: TProductInfo);
    function CartIndex: Integer;
    procedure PrintSale(const Saved: TSavedSale);
  public
    constructor Create(AOwner: TComponent); override;
    destructor Destroy; override;
    { On showing the page: the catalog and the cash as the sync left them. }
    procedure Start(ASession: TSession);
    { F2 to Esc, from the window (KeyPreview); True when the key was the PDV's. }
    function HandleKey(Key: Word; Shift: TShiftState): Boolean;
    property Draft: TSaleDraft read FDraft;
    { After a sale is saved (the window wakes the sync). }
    property OnSaved: TNotifyEvent read FOnSaved write FOnSaved;
  end;

implementation

{$R *.lfm}

uses
  Dialogs, uSaleMath, uReceipt, uApi, fPayment, fCustomer;

constructor TPosFrame.Create(AOwner: TComponent);
begin
  inherited Create(AOwner);
  FDraft := TSaleDraft.Create;
end;

destructor TPosFrame.Destroy;
begin
  FDraft.Free;
  inherited Destroy;
end;

procedure TPosFrame.Start(ASession: TSession);
var
  C: TCategoryInfo;
  Keep: string;
begin
  FSession := ASession;
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  Keep := '';
  if (CategoryBox.ItemIndex > 0) and (CategoryBox.ItemIndex <= Length(FCategories)) then
    Keep := FCategories[CategoryBox.ItemIndex - 1].Id;
  FCategories := Categories(FSession.Db);
  CategoryBox.Items.BeginUpdate;
  try
    CategoryBox.Items.Clear;
    CategoryBox.Items.Add('Todas as categorias');
    for C in FCategories do
    begin
      CategoryBox.Items.Add(C.Name);
      if C.Id = Keep then
        CategoryBox.ItemIndex := CategoryBox.Items.Count - 1;
    end;
  finally
    CategoryBox.Items.EndUpdate;
  end;
  if CategoryBox.ItemIndex < 0 then
    CategoryBox.ItemIndex := 0;
  LoadProducts;
  ShowCash;
  ShowCart;
end;

procedure TPosFrame.ShowCash;
begin
  if (FSession = nil) or (FSession.Db = nil) then
    Exit;
  FCash := OpenCashSession(FSession.Db, FSession.StoreId, FSession.UserId);
  if FCash <> '' then
  begin
    CashLabel.Caption := 'Caixa aberto';
    CashButton.Visible := False;
  end
  else
  begin
    CashLabel.Caption := 'Caixa fechado: abra para vender';
    CashButton.Visible := FSession.Can('cash_sessions.open');
  end;
end;

procedure TPosFrame.LoadProducts;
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
  FProducts := FindProducts(FSession.Db, Trim(SearchEdit.Text), Category, FSession.StoreId);
  ProductsList.Items.BeginUpdate;
  try
    ProductsList.Items.Clear;
    for P in FProducts do
    begin
      Row := ProductsList.Items.Add;
      Row.Caption := P.Name;
      if P.Barcode <> '' then
        Row.SubItems.Add(P.Sku + ' · ' + P.Barcode)
      else
        Row.SubItems.Add(P.Sku);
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
end;

procedure TPosFrame.ShowCart;
var
  Totals: TTotals;
  I: Integer;
  Row: TListItem;
  Keep: Integer;
begin
  Keep := CartIndex;
  Totals := FDraft.Totals;
  CartList.Items.BeginUpdate;
  try
    CartList.Items.Clear;
    for I := 0 to FDraft.Count - 1 do
    begin
      Row := CartList.Items.Add;
      Row.Caption := FDraft[I].Name;
      Row.SubItems.Add(FormatQuantity(FDraft[I].Quantity) + ' x ' + FormatMoney(FDraft[I].UnitPrice, False));
      if FDraft[I].DiscountPercent > 0 then
        Row.SubItems.Add(FormatMoney(Totals.Lines[I].Total, False) + ' (-' + FormatPercent(FDraft[I].DiscountPercent) + ')')
      else
        Row.SubItems.Add(FormatMoney(Totals.Lines[I].Total, False));
    end;
  finally
    CartList.Items.EndUpdate;
  end;
  if Keep >= CartList.Items.Count then
    Keep := CartList.Items.Count - 1;
  if Keep >= 0 then
    CartList.ItemIndex := Keep;
  if FDraft.Customer.Name <> '' then
    CustomerButton.Caption := 'Cliente: ' + FDraft.Customer.Name + ' (F4)'
  else
    CustomerButton.Caption := 'Cliente: consumidor (F4)';
  SubtotalLabel.Caption := 'Subtotal ' + FormatMoney(Totals.Subtotal);
  if Totals.Discount > 0 then
    DiscountLabel.Caption := 'Desconto -' + FormatMoney(Totals.Discount) + ' (' + FormatPercent(DiscountPercentOf(Totals)) + ')'
  else
    DiscountLabel.Caption := 'Desconto —';
  TotalLabel.Caption := FormatMoney(Totals.Total);
  PayButton.Enabled := FDraft.Count > 0;
  RemoveButton.Enabled := FDraft.Count > 0;
  QuantityButton.Enabled := FDraft.Count > 0;
  DiscountButton.Enabled := FDraft.Count > 0;
  CancelButton.Enabled := (FDraft.Count > 0) or (FDraft.Customer.Id <> '');
end;

function TPosFrame.CartIndex: Integer;
begin
  Result := CartList.ItemIndex;
  if (Result < 0) and (CartList.Items.Count > 0) then
    Result := CartList.Items.Count - 1;
end;

procedure TPosFrame.AddProduct(const Product: TProductInfo);
begin
  if Product.Price <= 0 then
  begin
    MessageDlg('PDV', Product.Name + ' está sem preço de venda.', mtWarning, [mbOK], 0);
    Exit;
  end;
  FDraft.Add(Product);
  ShowCart;
  CartList.ItemIndex := CartList.Items.Count - 1;
  // A product sold by the kilo asks the weight
  if Product.AllowFraction then
    QuantityButtonClick(nil);
end;

procedure TPosFrame.SearchEditChange(Sender: TObject);
begin
  LoadProducts;
end;

procedure TPosFrame.SearchEditKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
var
  Product: TProductInfo;
  Code: string;
begin
  case Key of
    VK_RETURN:
      begin
        Key := 0;
        Code := Trim(SearchEdit.Text);
        if Code = '' then
          Exit;
        // The barcode (or SKU) exactly, as a reader types it; else the first of the list
        if ProductByCode(FSession.Db, Code, FSession.StoreId, Product) then
          AddProduct(Product)
        else if Length(FProducts) = 1 then
          AddProduct(FProducts[0])
        else if Length(FProducts) > 1 then
        begin
          ProductsList.SetFocus;
          Exit;
        end
        else
        begin
          MessageDlg('PDV', 'Nenhum produto com "' + Code + '".', mtInformation, [mbOK], 0);
          Exit;
        end;
        SearchEdit.Text := '';
      end;
    VK_DOWN:
      begin
        Key := 0;
        ProductsList.SetFocus;
      end;
  end;
end;

procedure TPosFrame.ProductsListDblClick(Sender: TObject);
begin
  if (ProductsList.ItemIndex >= 0) and (ProductsList.ItemIndex <= High(FProducts)) then
    AddProduct(FProducts[ProductsList.ItemIndex]);
end;

procedure TPosFrame.ProductsListKeyDown(Sender: TObject; var Key: Word; Shift: TShiftState);
begin
  if Key = VK_RETURN then
  begin
    Key := 0;
    ProductsListDblClick(Sender);
  end;
end;

procedure TPosFrame.CategoryBoxChange(Sender: TObject);
begin
  LoadProducts;
end;

procedure TPosFrame.QuantityButtonClick(Sender: TObject);
var
  I: Integer;
  Typed: string;
  Quantity: TQuantity;
begin
  I := CartIndex;
  if I < 0 then
    Exit;
  Typed := FormatQuantity(FDraft[I].Quantity);
  if not InputQuery('Quantidade', FDraft[I].Name, Typed) then
    Exit;
  try
    Quantity := ParseQuantity(Typed);
  except
    on EConvertError do
    begin
      MessageDlg('PDV', 'Digite uma quantidade, como 2 ou 0,350.', mtWarning, [mbOK], 0);
      Exit;
    end;
  end;
  if (not FDraft[I].AllowFraction) and (Quantity mod 10000 <> 0) then
  begin
    MessageDlg('PDV', FDraft[I].Name + ' é vendido por unidade.', mtWarning, [mbOK], 0);
    Exit;
  end;
  FDraft.SetQuantity(I, Quantity);
  ShowCart;
end;

procedure TPosFrame.CartListDblClick(Sender: TObject);
begin
  QuantityButtonClick(Sender);
end;

procedure TPosFrame.RemoveButtonClick(Sender: TObject);
var
  I: Integer;
begin
  I := CartIndex;
  if I < 0 then
    Exit;
  FDraft.Remove(I);
  ShowCart;
end;

procedure TPosFrame.CustomerButtonClick(Sender: TObject);
var
  Customer: TCustomerInfo;
begin
  Customer := FDraft.Customer;
  if TCustomerForm.Execute(FSession.Db, Customer) then
  begin
    FDraft.Customer := Customer;
    ShowCart;
  end;
end;

procedure TPosFrame.DiscountButtonClick(Sender: TObject);
var
  Typed: string;
  Mode: TGeneralDiscount;
  Value: Int64;
  OldMode: TGeneralDiscount;
  OldValue: Int64;
  Totals: TTotals;
begin
  if FDraft.Count = 0 then
    Exit;
  if FDraft.Discount = 0 then
    Typed := ''
  else if FDraft.DiscountMode = gdPercent then
    Typed := FormatPercent(FDraft.Discount)
  else
    Typed := FormatMoney(FDraft.Discount, False);
  if not InputQuery('Desconto na venda', 'Em reais (5,00) ou em porcento (10%):', Typed) then
    Exit;
  try
    if Pos('%', Typed) > 0 then
    begin
      Mode := gdPercent;
      Value := ParsePercent(Typed);
    end
    else
    begin
      Mode := gdAmount;
      Value := ParseMoney(Typed);
    end;
  except
    on EConvertError do
    begin
      MessageDlg('PDV', 'Digite um valor (5,00) ou um percentual (10%).', mtWarning, [mbOK], 0);
      Exit;
    end;
  end;
  OldMode := FDraft.DiscountMode;
  OldValue := FDraft.Discount;
  FDraft.DiscountMode := Mode;
  FDraft.Discount := Value;
  Totals := FDraft.Totals;
  if (Value < 0) or (Totals.Total < 0) or ((Mode = gdPercent) and (Value > 10000)) then
  begin
    FDraft.DiscountMode := OldMode;
    FDraft.Discount := OldValue;
    MessageDlg('PDV', 'O desconto passa do valor da venda.', mtWarning, [mbOK], 0);
    Exit;
  end;
  // Above the limit the API asks sales.discount_override (docs/04 §11.1); refused here first
  if (DiscountPercentOf(Totals) > MaxDiscountWithoutApproval) and not FSession.Can('sales.discount_override') then
  begin
    FDraft.DiscountMode := OldMode;
    FDraft.Discount := OldValue;
    MessageDlg('PDV', Format('Desconto acima de %s pede a aprovação de um gerente.',
      [FormatPercent(MaxDiscountWithoutApproval)]), mtWarning, [mbOK], 0);
    Exit;
  end;
  ShowCart;
end;

procedure TPosFrame.CashButtonClick(Sender: TObject);
var
  Typed: string;
  Opening: TMoney;
begin
  Typed := '0,00';
  if not InputQuery('Abrir caixa', 'Valor inicial em dinheiro (troco):', Typed) then
    Exit;
  try
    Opening := ParseMoney(Typed);
  except
    on EConvertError do
    begin
      MessageDlg('PDV', 'Digite um valor, como 100,00.', mtWarning, [mbOK], 0);
      Exit;
    end;
  end;
  Screen.Cursor := crHourGlass;
  try
    try
      FCash := OpenCash(FSession.Db, FSession.Api, FSession.StoreId, Opening);
    except
      on E: ENetworkError do
      begin
        MessageDlg('PDV', 'Abrir o caixa pede conexão com a internet.', mtWarning, [mbOK], 0);
        Exit;
      end;
      on E: Exception do
      begin
        MessageDlg('PDV', E.Message, mtWarning, [mbOK], 0);
        Exit;
      end;
    end;
  finally
    Screen.Cursor := crDefault;
  end;
  ShowCash;
end;

procedure TPosFrame.PayButtonClick(Sender: TObject);
var
  Saved: TSavedSale;
  Methods: TPaymentMethods;
begin
  if FDraft.Count = 0 then
    Exit;
  ShowCash;
  if FCash = '' then
  begin
    MessageDlg('PDV', 'Abra o caixa para vender.', mtWarning, [mbOK], 0);
    Exit;
  end;
  if FDraft.Totals.Total <= 0 then
  begin
    MessageDlg('PDV', 'O total da venda deve ser maior que zero.', mtWarning, [mbOK], 0);
    Exit;
  end;
  Methods := PosPaymentMethods(FSession.Db);
  if Length(Methods) = 0 then
  begin
    MessageDlg('PDV', 'Nenhuma forma de pagamento disponível no PDV.', mtWarning, [mbOK], 0);
    Exit;
  end;
  FDraft.ClearPayments;
  if not TPaymentForm.Execute(FDraft, Methods) then
    Exit;
  try
    Saved := SaveSale(FSession.Db, FDraft, FSession.StoreId, FSession.Config.Station);
  except
    on E: Exception do
    begin
      MessageDlg('PDV', 'A venda não foi gravada: ' + E.Message, mtError, [mbOK], 0);
      Exit;
    end;
  end;
  PrintSale(Saved);
  if Saved.Change > 0 then
    MessageDlg('Venda ' + Saved.Code, 'Troco: ' + FormatMoney(Saved.Change), mtInformation, [mbOK], 0);
  FDraft.Clear;
  ShowCart;
  LoadProducts;
  if Assigned(FOnSaved) then
    FOnSaved(Self);
  SearchEdit.SetFocus;
end;

procedure TPosFrame.PrintSale(const Saved: TSavedSale);
var
  Info: TReceiptInfo;
  Lines: TStringList;
begin
  Info := Default(TReceiptInfo);
  Info.Company := FSession.CompanyName;
  Info.Document := FSession.CompanyDocument;
  Info.Store := FSession.StoreName;
  Info.OperatorName := FSession.UserName;
  Info.Code := Saved.Code;
  Info.Provisional := True;
  Info.At := Now;
  Lines := ReceiptLines(Info, FDraft);
  try
    try
      PrintReceipt(Lines, FSession.Config.ReceiptPrinter);
    except
      // The sale is saved: a printer off or out of paper does not undo it
      on E: Exception do
        MessageDlg('Comprovante', 'A venda ' + Saved.Code + ' foi gravada, mas o comprovante não saiu: ' +
          E.Message, mtWarning, [mbOK], 0);
    end;
  finally
    Lines.Free;
  end;
end;

procedure TPosFrame.CancelButtonClick(Sender: TObject);
begin
  if FDraft.Count = 0 then
  begin
    FDraft.Clear;
    ShowCart;
    Exit;
  end;
  if MessageDlg('Cancelar', 'Cancelar a venda em andamento?', mtConfirmation, [mbYes, mbNo], 0) <> mrYes then
    Exit;
  FDraft.Clear;
  ShowCart;
  SearchEdit.SetFocus;
end;

function TPosFrame.HandleKey(Key: Word; Shift: TShiftState): Boolean;
begin
  Result := True;
  case Key of
    VK_F2:
      begin
        SearchEdit.SetFocus;
        SearchEdit.SelectAll;
      end;
    VK_F3:
      QuantityButtonClick(nil);
    VK_F4:
      CustomerButtonClick(nil);
    VK_F6:
      DiscountButtonClick(nil);
    VK_F9:
      PayButtonClick(nil);
    VK_ESCAPE:
      CancelButtonClick(nil);
    VK_DELETE:
      if CartList.Focused then
        RemoveButtonClick(nil)
      else
        Result := False;
  else
    Result := False;
  end;
end;

end.
