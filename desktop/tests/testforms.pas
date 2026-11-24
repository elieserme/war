{ The forms at 100%, 150% and 200% (docs/12 §6): each form is scaled by the LCL from its 96 DPI design
  to 144 and 192 DPI, as on a monitor of that scale, and grows in proportion; with DESKTOP_SNAPSHOTS
  set to a folder, a PNG of each form at each DPI goes there, to look at. }
unit testForms;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry;

type
  TFormsTest = class(TTestCase)
  published
    procedure TheFormsGrowWithTheDpi;
  end;

implementation

uses
  Windows, Forms, Controls, Graphics, uConfig, uSession, uSale, uSaleMath, fLogin, fMain, fPayment, fCustomer, fServiceOrder,
  testCore;

{ Shows a dialog off the screen at a DPI, as on a monitor of that scale. }
procedure ShowAt(Form: TCustomForm; Ppi: Integer);
begin
  Form.Left := -4000;
  Form.Show;
  if Ppi <> 96 then
    Form.AutoAdjustLayout(lapAutoAdjustForDPI, 96, Ppi, Form.Width, MulDiv(Form.Width, Ppi, 96));
  Application.ProcessMessages;
end;

const
  Scales: array[0..2] of Integer = (96, 144, 192);

procedure Snapshot(Form: TCustomForm; const Name: string; Ppi: Integer);
var
  Dir: string;
  Bitmap: TBitmap;
  Png: TPortableNetworkGraphic;
begin
  Dir := SysUtils.GetEnvironmentVariable('DESKTOP_SNAPSHOTS');
  if Dir = '' then
    Exit;
  ForceDirectories(Dir);
  Bitmap := Form.GetFormImage;
  Png := TPortableNetworkGraphic.Create;
  try
    Png.Assign(Bitmap);
    Png.SaveToFile(IncludeTrailingPathDelimiter(Dir) + Format('%s-%d.png', [Name, Ppi]));
  finally
    Png.Free;
    Bitmap.Free;
  end;
end;

procedure TFormsTest.TheFormsGrowWithTheDpi;
var
  Dir: string;
  Config: TAppConfig;
  Session: TSession;
  Ppi, BaseWidth, BaseButton: Integer;
  Login: TLoginForm;
  Main: TMainForm;
  Payment: TPaymentForm;
  Customer: TCustomerForm;
  Order: TServiceOrderForm;
  Draft: TSaleDraft;
  Product: TProductInfo;
  Methods: TPaymentMethods;
begin
  Draft := TSaleDraft.Create;
  Product := Default(TProductInfo);
  Product.Id := 'p1';
  Product.Name := 'Café 500 g';
  Product.Price := 1890;
  Draft.Add(Product, 20000);
  SetLength(Methods, 2);
  Methods[0].Id := 'm1';
  Methods[0].Name := 'Dinheiro';
  Methods[0].AllowsChange := True;
  Methods[0].MaxInstallments := 1;
  Methods[1].Id := 'm2';
  Methods[1].Name := 'Crédito';
  Methods[1].MaxInstallments := 6;
  Draft.AddPayment(Methods[1], 1000, 0, 2);
  Dir := TempDir;
  Config := TAppConfig.Create(Dir);
  Session := TSession.Create(Config);
  try
    for Ppi in Scales do
    begin
      Login := TLoginForm.Create(nil);
      try
        Login.Session := Session;
        Login.Left := -4000;
        Login.EmailEdit.Text := 'dono@loja.test';
        Login.PasswordEdit.Text := 'senha';
        Login.Show;
        // As when the window moves to a monitor at that DPI (the LCL answers WM_DPICHANGED the same way)
        if Ppi <> 96 then
          Login.AutoAdjustLayout(lapAutoAdjustForDPI, 96, Ppi, Login.Width, MulDiv(Login.Width, Ppi, 96));
        Application.ProcessMessages;
        if Ppi = 96 then
        begin
          BaseWidth := Login.Width;
          BaseButton := Login.SignInButton.Height;
        end
        else
        begin
          AssertEquals('login width at ' + IntToStr(Ppi), MulDiv(BaseWidth, Ppi, 96), Login.Width);
          AssertTrue('button height at ' + IntToStr(Ppi), Abs(Login.SignInButton.Height - MulDiv(BaseButton, Ppi, 96)) <= 2);
        end;
        Snapshot(Login, 'login', Ppi);
      finally
        Login.Free;
      end;

      Main := TMainForm.Create(nil);
      try
        Main.Session := Session;
        Main.WindowState := wsNormal;
        Main.Left := -4000;
        Main.Show;
        // As when the window moves to a monitor at that DPI (the LCL answers WM_DPICHANGED the same way)
        if Ppi <> 96 then
          Main.AutoAdjustLayout(lapAutoAdjustForDPI, 96, Ppi, Main.Width, MulDiv(Main.Width, Ppi, 96));
        // After the show, which fills them from the session (empty here)
        Main.CompanyLabel.Caption := 'Loja Demo';
        Main.StoreButton.Caption := 'Loja Centro';
        Main.UserButton.Caption := 'Helena Duarte';
        Application.ProcessMessages;
        AssertEquals('side menu at ' + IntToStr(Ppi), MulDiv(220, Ppi, 96), Main.SidePanel.Width);
        AssertTrue('the PDV is the first page', Main.PosFrame.Visible);
        AssertEquals('cart at ' + IntToStr(Ppi), MulDiv(360, Ppi, 96), Main.PosFrame.CartPanel.Width);
        Snapshot(Main, 'main', Ppi);
        Main.OrdersButton.Click;
        Application.ProcessMessages;
        AssertTrue('the orders page', Main.OrdersFrame.Visible and not Main.PosFrame.Visible);
        AssertEquals('order detail at ' + IntToStr(Ppi), MulDiv(320, Ppi, 96), Main.OrdersFrame.DetailMemo.Width);
        Snapshot(Main, 'orders', Ppi);
        Main.ProductsButton.Click;
        Application.ProcessMessages;
        AssertTrue('the products page', Main.ProductsFrame.Visible and not Main.OrdersFrame.Visible);
        AssertEquals('stock at ' + IntToStr(Ppi), MulDiv(172, Ppi, 96), Main.ProductsFrame.StockPanel.Height);
        Snapshot(Main, 'products', Ppi);
      finally
        Main.Free;
      end;

      Payment := TPaymentForm.Create(nil);
      try
        Payment.Prepare(Draft, Methods);
        ShowAt(Payment, Ppi);
        AssertEquals('payment at ' + IntToStr(Ppi), MulDiv(600, Ppi, 96), Payment.Width);
        AssertEquals('methods at ' + IntToStr(Ppi), MulDiv(200, Ppi, 96), Payment.MethodsPanel.Width);
        AssertEquals('the rest to pay', 'Falta R$ 27,80', Payment.RemainingLabel.Caption);
        Snapshot(Payment, 'payment', Ppi);
      finally
        Payment.Free;
      end;

      Customer := TCustomerForm.Create(nil);
      try
        ShowAt(Customer, Ppi);
        AssertEquals('customer at ' + IntToStr(Ppi), MulDiv(480, Ppi, 96), Customer.Width);
        Snapshot(Customer, 'customer', Ppi);
      finally
        Customer.Free;
      end;

      Order := TServiceOrderForm.Create(nil);
      try
        ShowAt(Order, Ppi);
        AssertEquals('order form at ' + IntToStr(Ppi), MulDiv(780, Ppi, 96), Order.Width);
        AssertEquals('Normal', Order.PriorityBox.Text);
        Snapshot(Order, 'order', Ppi);
      finally
        Order.Free;
      end;
    end;
  finally
    Draft.Free;
    Session.Free;
    Config.Free;
    RemoveDir(Dir);
  end;
end;

initialization
  RegisterTest(TFormsTest);

end.
