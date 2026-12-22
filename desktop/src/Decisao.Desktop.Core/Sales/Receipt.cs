using System.Globalization;
using System.Text.Json.Nodes;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.Sales;

public sealed record ReceiptInfo(string Company, string Document, string Store, string OperatorName, string Code, bool Provisional,
    DateTimeOffset At);

/// <summary>
/// The receipt of a sale on a printer of 80 mm (or any other, the text is the same): the company, the
/// code (provisional while the sale has not reached the API: "D03-000124 (provisório)"), the items,
/// the totals, the payments and the change. It is not a fiscal document, and says so. With the NFC-e
/// authorized (docs/11 §14), the receipt is the DANFE NFC-e, built from the data of the API
/// (<see cref="OfPrint"/>), with the QR code. The lines are built apart from the printing, so the
/// tests read them.
/// </summary>
public static class Receipt
{
    /// <summary>The characters of a line of 80 mm in a monospaced font at 8 pt.</summary>
    public const int Width = 42;

    public static string Rule => new('-', Width);

    /// <summary>A line that starts with this is a QR code (the rest is its text): the printer draws it.</summary>
    public const string QrMarker = "\u001DQR:";

    /// <summary>The QR text of a line, or null when it is a line of text.</summary>
    public static string? QrOf(string line) => line.StartsWith(QrMarker, StringComparison.Ordinal) ? line[QrMarker.Length..] : null;

    static string Center(string text)
    {
        var room = Width - text.Length;
        return room > 1 ? new string(' ', room / 2) + text : text;
    }

    /// <summary>Text on the left and value on the right of one line.</summary>
    public static string Spread(string text, string value) =>
        text + new string(' ', Math.Max(1, Width - text.Length - value.Length)) + value;

    /// <summary>The text in lines of the width, cut at the spaces.</summary>
    public static void Wrap(List<string> lines, string text)
    {
        var rest = text.TrimEnd(); // the indent of a detail line stays
        while (rest.Length > Width)
        {
            var cut = Width;
            while (cut > 1 && rest[cut] != ' ')
                cut--;
            if (cut <= 1)
                cut = Width;
            lines.Add(rest[..cut]);
            rest = rest[cut..].TrimStart();
        }
        if (rest.Length > 0)
            lines.Add(rest);
    }

    public static List<string> Lines(ReceiptInfo info, SaleDraft draft)
    {
        var lines = new List<string>();
        var totals = draft.Totals();
        lines.Add(Center(info.Company));
        if (info.Document.Length > 0)
            lines.Add(Center(info.Document));
        if (info.Store.Length > 0)
            lines.Add(Center(info.Store));
        lines.Add(Rule);
        lines.Add("Venda " + info.Code + (info.Provisional ? " (provisório)" : ""));
        lines.Add(info.At.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + "  " + info.OperatorName);
        if (draft.Customer.Name.Length > 0)
            Wrap(lines, "Cliente: " + draft.Customer.Name);
        lines.Add(Rule);
        for (var i = 0; i < draft.Count; i++)
        {
            var item = draft[i];
            Wrap(lines, item.Name);
            lines.Add(Spread("  " + FormatQuantity(item.Quantity) + " x " + FormatMoney(item.UnitPrice, false),
                FormatMoney(totals.Lines[i].Total, false)));
            if (totals.Lines[i].Discount > 0)
                lines.Add("  desconto " + FormatPercent(item.DiscountPercent) + ": -" + FormatMoney(totals.Lines[i].Discount, false));
            if (item.Lots.Count > 0)
                Wrap(lines, (item.Tracking == Stock.Lots.Serial ? "  Série: " : "  Lote: ") + Stock.Lots.Summary(item.Lots, item.Tracking));
        }
        lines.Add(Rule);
        lines.Add(Spread("Subtotal", FormatMoney(totals.Subtotal)));
        if (totals.Discount > 0)
            lines.Add(Spread("Desconto", "-" + FormatMoney(totals.Discount)));
        lines.Add(Spread("TOTAL", FormatMoney(totals.Total)));
        lines.Add(Rule);
        foreach (var pay in draft.Payments)
        {
            var count = draft.Plan is { } plan && plan.PaymentId == pay.Id ? plan.Dues.Length : pay.Installments;
            lines.Add(Spread(count > 1 ? $"{pay.MethodName} {count}x" : pay.MethodName, FormatMoney(pay.Amount)));
            if (pay.Received > 0)
                lines.Add(Spread("  recebido", FormatMoney(pay.Received)));
        }
        if (draft.Plan is { } reviewed)
            foreach (var due in reviewed.Dues)
                lines.Add(Spread($"Vence {due.Date:dd/MM/yyyy}", FormatMoney(due.Amount)));
        if (draft.Change > 0)
            lines.Add(Spread("Troco", FormatMoney(draft.Change)));
        lines.Add(Rule);
        lines.Add(Center("Não é documento fiscal"));
        if (info.Provisional)
            Wrap(lines, "O código definitivo da venda sai quando ela chega no sistema.");
        return lines;
    }

    /// <summary>The key of access in groups of 4 (as the DANFE prints it), in lines of the width.</summary>
    static void Key(List<string> lines, string key)
    {
        var groups = Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)));
        Wrap(lines, string.Join(' ', groups));
    }

    static long Money(JsonNode? node, string name) => ParseMoney(node.Str(name));

    /// <summary>
    /// The receipt of a sale from GET /sales-orders/{id}/print: the DANFE NFC-e when the sale has one
    /// authorized (nfce), else the receipt that is not a fiscal document. The layout follows the
    /// DANFE NFC-e of the SEFAZ in its simple form: the issuer, the items, the totals and the payments,
    /// the consultation by the key, the consumer, the number and the QR code.
    /// </summary>
    public static List<string> OfPrint(JsonObject print, string operatorName)
    {
        var lines = new List<string>();
        var company = print["company"];
        var store = print["store"];
        var order = print["order"];
        var nfce = print["nfce"] as JsonObject;
        Wrap(lines, Center(company.Str("name")));
        if (company.Str("document") is { Length: > 0 } document)
            lines.Add(Center("CNPJ " + document));
        if ((store.Str("address") is { Length: > 0 } a ? a : company.Str("address")) is { Length: > 0 } address)
            Wrap(lines, address);
        lines.Add(Rule);
        if (nfce is not null)
        {
            Wrap(lines, Center("DANFE NFC-e - Documento Auxiliar"));
            Wrap(lines, Center("da Nota Fiscal de Consumidor Eletrônica"));
            lines.Add(Rule);
        }
        lines.Add("Venda " + order.Str("code"));
        var at = order.Str("completedAt") is { Length: > 0 } done ? done : order.Str("createdAt");
        lines.Add((Json.Local(at) is { Length: > 0 } local ? local + "  " : "") + operatorName);
        lines.Add(Rule);
        var items = order.Array("items") ?? [];
        var n = 0;
        foreach (var item in items)
        {
            n++;
            Wrap(lines, $"{n:000} {item.Str("description")}");
            lines.Add(Spread("  " + FormatQuantity(ParseQuantity(item.Str("quantity"))) + " " + item.Str("unitCode") + " x " +
                FormatMoney(Money(item, "unitPrice"), false), FormatMoney(Money(item, "total"), false)));
            if (Money(item, "discountAmount") > 0)
                lines.Add("  desconto: -" + FormatMoney(Money(item, "discountAmount"), false));
        }
        lines.Add(Rule);
        lines.Add(Spread("Qtd. total de itens", n.ToString(CultureInfo.InvariantCulture)));
        lines.Add(Spread("Subtotal", FormatMoney(Money(order, "subtotal"))));
        var discount = Money(order, "discountAmount");
        if (discount > 0)
            lines.Add(Spread("Desconto", "-" + FormatMoney(discount)));
        var others = Money(order, "freightAmount") + Money(order, "otherAmount");
        if (others > 0)
            lines.Add(Spread("Acréscimos", FormatMoney(others)));
        lines.Add(Spread(nfce is null ? "TOTAL" : "VALOR A PAGAR", FormatMoney(Money(order, "total"))));
        lines.Add(Rule);
        lines.Add(Spread("FORMA DE PAGAMENTO", "VALOR PAGO"));
        foreach (var pay in print.Array("payments") ?? [])
        {
            var installments = pay.Int("installments", 1);
            var method = pay.Str("method");
            lines.Add(Spread(installments > 1 ? $"{method} {installments}x" : method,
                FormatMoney(Money(pay, "receivedAmount") > 0 ? Money(pay, "receivedAmount") : Money(pay, "amount"))));
        }
        if (nfce is null && order.Bool("scheduleApplied"))
            foreach (var due in order.Array("schedule") ?? [])
                if (DateOnly.TryParseExact(due.Str("dueDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    lines.Add(Spread($"Vence {date:dd/MM/yyyy}", FormatMoney(Money(due, "amount"))));
        if (Money(order, "changeAmount") > 0)
            lines.Add(Spread("Troco", FormatMoney(Money(order, "changeAmount"))));
        lines.Add(Rule);
        var customer = print["customer"];
        if (nfce is null)
        {
            if (customer.Str("name") is { Length: > 0 } name)
                Wrap(lines, "Cliente: " + name);
            lines.Add(Center("Não é documento fiscal"));
            return lines;
        }
        Danfe(lines, nfce.Str("environment"), nfce.Bool("contingency"), false, nfce.Str("consultUrl"), nfce.Str("accessKey"),
            customer.Str("document"), customer.Str("name"), nfce.Str("number"), nfce.Str("series"),
            Json.Local(nfce.Str("authorizedAt"), "dd/MM/yyyy HH:mm:ss"), nfce.Str("qrCode"));
        return lines;
    }

    /// <summary>The end of the DANFE NFC-e: the environment, the contingency, the consultation by the key, the
    /// consumer, the number and the QR code.</summary>
    internal static void Danfe(List<string> lines, string environment, bool contingency, bool pending, string consultUrl, string key,
        string document, string name, string number, string series, string at, string qr)
    {
        if (environment != "producao")
        {
            Wrap(lines, Center("EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO"));
            Wrap(lines, Center("SEM VALOR FISCAL"));
            lines.Add(Rule);
        }
        if (contingency)
        {
            Wrap(lines, Center("EMITIDA EM CONTINGÊNCIA"));
            if (pending)
                Wrap(lines, Center("Pendente de autorização"));
            lines.Add(Rule);
        }
        if (consultUrl.Length > 0)
        {
            Wrap(lines, "Consulte pela Chave de Acesso em");
            Wrap(lines, consultUrl);
        }
        Key(lines, key);
        lines.Add(Rule);
        if (document.Length > 0)
            Wrap(lines, "CONSUMIDOR " + (document.Length > 11 ? "CNPJ " : "CPF ") + document + (name.Length > 0 ? " " + name : ""));
        else
            lines.Add("CONSUMIDOR NÃO IDENTIFICADO");
        Wrap(lines, $"NFC-e nº {number} Série {series} {at}".TrimEnd());
        if (qr.Length > 0)
            lines.Add(QrMarker + qr);
    }

    /// <summary>
    /// The DANFE NFC-e of a sale issued here without the internet (docs/12 §4.5): from the sale being
    /// printed and the nota of the contingency, "EMITIDA EM CONTINGÊNCIA - Pendente de autorização", with
    /// the key and the QR code signed by this computer.
    /// </summary>
    public static List<string> Contingency(ReceiptInfo info, SaleDraft draft, ContingencyNote note)
    {
        var lines = new List<string>();
        var totals = draft.Totals();
        Wrap(lines, Center(info.Company));
        if (info.Document.Length > 0)
            lines.Add(Center(info.Document));
        if (info.Store.Length > 0)
            Wrap(lines, Center(info.Store));
        lines.Add(Rule);
        Wrap(lines, Center("DANFE NFC-e - Documento Auxiliar"));
        Wrap(lines, Center("da Nota Fiscal de Consumidor Eletrônica"));
        lines.Add(Rule);
        lines.Add("Venda " + info.Code + (info.Provisional ? " (provisório)" : ""));
        lines.Add(info.At.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + "  " + info.OperatorName);
        lines.Add(Rule);
        for (var i = 0; i < draft.Count; i++)
        {
            var item = draft[i];
            Wrap(lines, $"{i + 1:000} {item.Name}");
            lines.Add(Spread("  " + FormatQuantity(item.Quantity) + " x " + FormatMoney(item.UnitPrice, false),
                FormatMoney(totals.Lines[i].Total, false)));
            if (totals.Lines[i].Discount > 0)
                lines.Add("  desconto: -" + FormatMoney(totals.Lines[i].Discount, false));
        }
        lines.Add(Rule);
        lines.Add(Spread("Qtd. total de itens", draft.Count.ToString(CultureInfo.InvariantCulture)));
        lines.Add(Spread("Subtotal", FormatMoney(totals.Subtotal)));
        if (totals.Discount > 0)
            lines.Add(Spread("Desconto", "-" + FormatMoney(totals.Discount)));
        lines.Add(Spread("VALOR A PAGAR", FormatMoney(totals.Total)));
        lines.Add(Rule);
        lines.Add(Spread("FORMA DE PAGAMENTO", "VALOR PAGO"));
        foreach (var pay in draft.Payments)
            lines.Add(Spread(pay.Installments > 1 ? $"{pay.MethodName} {pay.Installments}x" : pay.MethodName,
                FormatMoney(pay.Received > 0 ? pay.Received : pay.Amount)));
        if (draft.Change > 0)
            lines.Add(Spread("Troco", FormatMoney(draft.Change)));
        lines.Add(Rule);
        var document = System.Text.RegularExpressions.Regex.Replace(draft.Customer.Document.ToUpperInvariant(), "[^0-9A-Z]", "");
        if (document.Length is not (11 or 14))
            document = "";
        Danfe(lines, note.Environment, true, true, note.ConsultUrl, note.AccessKey, document,
            document.Length > 0 ? draft.Customer.Name : "", note.Number.ToString(CultureInfo.InvariantCulture),
            note.Series.ToString(CultureInfo.InvariantCulture), note.IssuedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss",
                CultureInfo.InvariantCulture), note.QrCode);
        return lines;
    }
}
