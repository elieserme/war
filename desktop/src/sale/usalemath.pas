{ The money of a sale as the API computes it (docs/04 §11.1), in whole numbers so no float error
  creeps in: money in cents, quantities in ten-thousandths, percents in hundredths. The rounding is
  HALF_UP, as the API and the computeTotals of the frontend do, and the tests use their examples. }
unit uSaleMath;

{$mode objfpc}{$H+}

interface

uses
  SysUtils;

type
  TMoney = Int64;     // cents
  TQuantity = Int64;  // 1/10000
  TPercent = Int64;   // 1/100 of a percent point (12.5% = 1250)

  TLineValues = record
    Quantity: TQuantity;
    UnitPrice: TMoney;
    DiscountPercent: TPercent;
  end;
  TLinesValues = array of TLineValues;

  TLineTotal = record
    Gross, Discount, Total: TMoney;
  end;

  TTotals = record
    Lines: array of TLineTotal;
    Subtotal: TMoney;
    { Of the lines and the general one. }
    Discount: TMoney;
    General: TMoney;
    Total: TMoney;
  end;

  TGeneralDiscount = (gdAmount, gdPercent);

{ "12,34", "12.34", "R$ 1.234,56" -> cents; '' -> 0. Raises EConvertError on anything else. }
function ParseMoney(const Text: string): TMoney;
{ "1,5" or "1.5" -> 15000. }
function ParseQuantity(const Text: string): TQuantity;
function ParsePercent(const Text: string): TPercent;
{ As the API takes and answers them: "12.34", "1.5000", "12.50". }
function MoneyText(Value: TMoney): string;
function QuantityText(Value: TQuantity): string;
function PercentText(Value: TPercent): string;
{ For the screen and the receipt: "R$ 1.234,56", "1,5", "12,5%". }
function FormatMoney(Value: TMoney; Symbol: Boolean = True): string;
function FormatQuantity(Value: TQuantity): string;
function FormatPercent(Value: TPercent): string;
{ A / B rounded HALF_UP (B > 0). }
function RoundDiv(A, B: Int64): Int64;

function ComputeTotals(const Lines: array of TLineValues; Mode: TGeneralDiscount; General: Int64;
  Freight: TMoney = 0; Other: TMoney = 0): TTotals;
{ The discount over the gross, in hundredths of a point (approval above 10%). }
function DiscountPercentOf(const Totals: TTotals): TPercent;

implementation

function RoundDiv(A, B: Int64): Int64;
begin
  if A >= 0 then
    Result := (A * 2 + B) div (B * 2)
  else
    Result := -((-A * 2 + B) div (B * 2));
end;

{ The digits of a decimal number written either way, scaled to Places decimals. }
function ParseScaled(const Text: string; Places: Integer): Int64;
var
  S, Whole, Fraction: string;
  C: Char;
  Negative: Boolean;
  LastComma, LastDot, Sep, I: Integer;
begin
  S := '';
  for C in Text do
    if C in ['0'..'9', ',', '.', '-'] then
      S := S + C
    else if not (C in [' ', 'R', '$', '%', #160]) then
      raise EConvertError.CreateFmt('Número inválido: %s', [Text]);
  if S = '' then
    Exit(0);
  Negative := S[1] = '-';
  if Negative then
    Delete(S, 1, 1);
  if Pos('-', S) > 0 then
    raise EConvertError.CreateFmt('Número inválido: %s', [Text]);
  // The last separator is the decimal one when both appear ("1.234,56", "1,234.56")
  LastComma := LastDelimiter(',', S);
  LastDot := LastDelimiter('.', S);
  Sep := LastComma;
  if LastDot > Sep then
    Sep := LastDot;
  // Only one kind and more than one of it ("1.234.567"), or three digits after a dot with
  // a comma elsewhere: thousands, not decimals
  if (Sep > 0) and (((LastComma = 0) or (LastDot = 0)) and
    (Length(S) - Length(StringReplace(S, S[Sep], '', [rfReplaceAll])) > 1)) then
    Sep := 0;
  if Sep > 0 then
  begin
    Whole := Copy(S, 1, Sep - 1);
    Fraction := Copy(S, Sep + 1, MaxInt);
  end
  else
  begin
    Whole := S;
    Fraction := '';
  end;
  Whole := StringReplace(StringReplace(Whole, '.', '', [rfReplaceAll]), ',', '', [rfReplaceAll]);
  if (Pos('.', Fraction) > 0) or (Pos(',', Fraction) > 0) then
    raise EConvertError.CreateFmt('Número inválido: %s', [Text]);
  if Whole = '' then
    Whole := '0';
  Result := StrToInt64(Whole);
  for I := 1 to Places do
  begin
    Result := Result * 10;
    if I <= Length(Fraction) then
      Inc(Result, Ord(Fraction[I]) - Ord('0'));
  end;
  // HALF_UP on the digit after the last place
  if (Length(Fraction) > Places) and (Fraction[Places + 1] >= '5') then
    Inc(Result);
  if Negative then
    Result := -Result;
end;

function ParseMoney(const Text: string): TMoney;
begin
  Result := ParseScaled(Text, 2);
end;

function ParseQuantity(const Text: string): TQuantity;
begin
  Result := ParseScaled(Text, 4);
end;

function ParsePercent(const Text: string): TPercent;
begin
  Result := ParseScaled(Text, 2);
end;

function ScaledText(Value: Int64; Places: Integer; const Sep: string): string;
var
  Negative: Boolean;
  Digits: string;
begin
  Negative := Value < 0;
  Digits := IntToStr(Abs(Value));
  while Length(Digits) <= Places do
    Digits := '0' + Digits;
  Result := Copy(Digits, 1, Length(Digits) - Places) + Sep + Copy(Digits, Length(Digits) - Places + 1, Places);
  if Negative then
    Result := '-' + Result;
end;

function MoneyText(Value: TMoney): string;
begin
  Result := ScaledText(Value, 2, '.');
end;

function QuantityText(Value: TQuantity): string;
begin
  Result := ScaledText(Value, 4, '.');
end;

function PercentText(Value: TPercent): string;
begin
  Result := ScaledText(Value, 2, '.');
end;

function Thousands(const Whole: string): string;
var
  I, N: Integer;
begin
  Result := '';
  N := 0;
  for I := Length(Whole) downto 1 do
  begin
    if (N > 0) and (N mod 3 = 0) then
      Result := '.' + Result;
    Result := Whole[I] + Result;
    Inc(N);
  end;
end;

function FormatMoney(Value: TMoney; Symbol: Boolean): string;
var
  Text: string;
begin
  Text := ScaledText(Abs(Value), 2, ',');
  Text := Thousands(Copy(Text, 1, Length(Text) - 3)) + Copy(Text, Length(Text) - 2, 3);
  if Symbol then
    Text := 'R$ ' + Text;
  if Value < 0 then
    Text := '-' + Text;
  Result := Text;
end;

{ Without the zeros at the end of the decimals ("1,5", "2"). }
function Trimmed(Value: Int64; Places: Integer): string;
begin
  Result := ScaledText(Value, Places, ',');
  while Result[Length(Result)] = '0' do
    SetLength(Result, Length(Result) - 1);
  if Result[Length(Result)] = ',' then
    SetLength(Result, Length(Result) - 1);
end;

function FormatQuantity(Value: TQuantity): string;
begin
  Result := Trimmed(Value, 4);
end;

function FormatPercent(Value: TPercent): string;
begin
  Result := Trimmed(Value, 2) + '%';
end;

function ComputeTotals(const Lines: array of TLineValues; Mode: TGeneralDiscount; General: Int64;
  Freight: TMoney; Other: TMoney): TTotals;
var
  I: Integer;
  LinesTotal, LinesDiscount: TMoney;
begin
  Result := Default(TTotals);
  SetLength(Result.Lines, Length(Lines));
  LinesTotal := 0;
  LinesDiscount := 0;
  for I := 0 to High(Lines) do
  begin
    Result.Lines[I].Gross := RoundDiv(Lines[I].Quantity * Lines[I].UnitPrice, 10000);
    Result.Lines[I].Discount := RoundDiv(Result.Lines[I].Gross * Lines[I].DiscountPercent, 10000);
    Result.Lines[I].Total := Result.Lines[I].Gross - Result.Lines[I].Discount;
    Inc(Result.Subtotal, Result.Lines[I].Gross);
    Inc(LinesDiscount, Result.Lines[I].Discount);
    Inc(LinesTotal, Result.Lines[I].Total);
  end;
  if Mode = gdPercent then
    Result.General := RoundDiv(LinesTotal * General, 10000)
  else
    Result.General := General;
  Result.Discount := LinesDiscount + Result.General;
  Result.Total := Result.Subtotal - Result.Discount + Freight + Other;
end;

function DiscountPercentOf(const Totals: TTotals): TPercent;
begin
  if Totals.Subtotal = 0 then
    Exit(0);
  Result := RoundDiv(Totals.Discount * 10000, Totals.Subtotal);
end;

end.
