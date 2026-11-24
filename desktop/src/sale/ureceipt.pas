{ The receipt of a sale on a printer of 80 mm (or any other, the text is the same): the company,
  the code (provisional while the sale has not reached the API: "D03-000124 (provisório)"), the
  items, the totals, the payments and the change. It is not a fiscal document, and says so; the
  NFC-e of the desktop comes later (docs/11 §12). The lines are built apart from the printing, so
  the tests read them. }
unit uReceipt;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, uSale;

const
  { The characters of a line of 80 mm in Courier at 8 pt. }
  ReceiptWidth = 42;

type
  TReceiptInfo = record
    Company, Document, Store, OperatorName: string;
    Code: string;
    Provisional: Boolean;
    At: TDateTime;
  end;

function ReceiptLines(const Info: TReceiptInfo; Draft: TSaleDraft): TStringList;
{ Prints on the printer of that name, or the default one of Windows (''). }
procedure PrintReceipt(Lines: TStrings; const PrinterName: string = '');

implementation

uses
  Graphics, Printers, LazUTF8, uSaleMath;

function Center(const Text: string): string;
var
  Room: Integer;
begin
  Result := Text;
  Room := ReceiptWidth - UTF8Length(Text);
  if Room > 1 then
    Result := StringOfChar(' ', Room div 2) + Text;
end;

{ Text on the left and Value on the right of one line. }
function Spread(const Text, Value: string): string;
var
  Room: Integer;
begin
  Room := ReceiptWidth - UTF8Length(Text) - UTF8Length(Value);
  if Room < 1 then
    Room := 1;
  Result := Text + StringOfChar(' ', Room) + Value;
end;

procedure Wrap(Lines: TStrings; const Text: string);
var
  Rest: string;
  Cut: Integer;
begin
  Rest := Text;
  while UTF8Length(Rest) > ReceiptWidth do
  begin
    Cut := ReceiptWidth;
    while (Cut > 1) and (UTF8Copy(Rest, Cut + 1, 1) <> ' ') do
      Dec(Cut);
    if Cut <= 1 then
      Cut := ReceiptWidth;
    Lines.Add(UTF8Copy(Rest, 1, Cut));
    Rest := TrimLeft(UTF8Copy(Rest, Cut + 1, MaxInt));
  end;
  if Rest <> '' then
    Lines.Add(Rest);
end;

function ReceiptLines(const Info: TReceiptInfo; Draft: TSaleDraft): TStringList;
var
  Totals: TTotals;
  Rule: string;
  I: Integer;
  Item: TSaleItem;
  Pay: TSalePayment;
  Code: string;
begin
  Result := TStringList.Create;
  Totals := Draft.Totals;
  Rule := StringOfChar('-', ReceiptWidth);
  Result.Add(Center(Info.Company));
  if Info.Document <> '' then
    Result.Add(Center(Info.Document));
  if Info.Store <> '' then
    Result.Add(Center(Info.Store));
  Result.Add(Rule);
  Code := 'Venda ' + Info.Code;
  if Info.Provisional then
    Code := Code + ' (provisório)';
  Result.Add(Code);
  Result.Add(FormatDateTime('dd/mm/yyyy hh:nn', Info.At) + '  ' + Info.OperatorName);
  if Draft.Customer.Name <> '' then
    Wrap(Result, 'Cliente: ' + Draft.Customer.Name);
  Result.Add(Rule);
  for I := 0 to Draft.Count - 1 do
  begin
    Item := Draft[I];
    Wrap(Result, Item.Name);
    Result.Add(Spread('  ' + FormatQuantity(Item.Quantity) + ' x ' + FormatMoney(Item.UnitPrice, False),
      FormatMoney(Totals.Lines[I].Total, False)));
    if Totals.Lines[I].Discount > 0 then
      Result.Add('  desconto ' + FormatPercent(Item.DiscountPercent) + ': -' + FormatMoney(Totals.Lines[I].Discount, False));
  end;
  Result.Add(Rule);
  Result.Add(Spread('Subtotal', FormatMoney(Totals.Subtotal)));
  if Totals.Discount > 0 then
    Result.Add(Spread('Desconto', '-' + FormatMoney(Totals.Discount)));
  Result.Add(Spread('TOTAL', FormatMoney(Totals.Total)));
  Result.Add(Rule);
  for I := 0 to Draft.PaymentCount - 1 do
  begin
    Pay := Draft.Payments[I];
    if Pay.Installments > 1 then
      Result.Add(Spread(Pay.MethodName + ' ' + IntToStr(Pay.Installments) + 'x', FormatMoney(Pay.Amount)))
    else
      Result.Add(Spread(Pay.MethodName, FormatMoney(Pay.Amount)));
    if Pay.Received > 0 then
      Result.Add(Spread('  recebido', FormatMoney(Pay.Received)));
  end;
  if Draft.Change > 0 then
    Result.Add(Spread('Troco', FormatMoney(Draft.Change)));
  Result.Add(Rule);
  Result.Add(Center('Não é documento fiscal'));
  if Info.Provisional then
    Wrap(Result, 'O código definitivo da venda sai quando ela chega no sistema.');
end;

procedure PrintReceipt(Lines: TStrings; const PrinterName: string);
var
  I, Y, Height, Margin: Integer;
begin
  if Printer.Printers.Count = 0 then
    raise Exception.Create('Nenhuma impressora instalada no Windows.');
  if PrinterName <> '' then
  begin
    I := Printer.Printers.IndexOf(PrinterName);
    if I < 0 then
      raise Exception.CreateFmt('A impressora "%s" não foi encontrada.', [PrinterName]);
    Printer.PrinterIndex := I;
  end
  else
    Printer.PrinterIndex := -1;
  Printer.Title := 'Comprovante';
  Printer.BeginDoc;
  try
    Printer.Canvas.Font.Name := 'Courier New';
    Printer.Canvas.Font.Size := 8;
    Printer.Canvas.Font.Color := clBlack;
    Height := Printer.Canvas.TextHeight('Ág');
    // About 2 mm of margin at the resolution of the printer
    Margin := Printer.XDPI * 2 div 25;
    Y := Margin;
    for I := 0 to Lines.Count - 1 do
    begin
      if Y + Height > Printer.PageHeight - Margin then
      begin
        Printer.NewPage;
        Y := Margin;
      end;
      Printer.Canvas.TextOut(Margin, Y, Lines[I]);
      Inc(Y, Height);
    end;
  finally
    Printer.EndDoc;
  end;
end;

end.
