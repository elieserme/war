using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

// The NF-e of a sale (docs/11 §5), for the Simples Nacional and the MEI (CSOSN): the products of
// the sale with their discounts, the freight and the other expenses apportioned, the customer as
// the destinatário (required), the payments of the sale. The NF-e of the parts of a delivered
// service order (docs/11 §11.1) is the same nota, with the share of the parts in the discount and
// the other expenses of the order, and the payments of its delivery. The series and the number are
// reserved in fiscal_settings in the transaction of the document; the number of a rejected NF-e
// (or of one the ACBr API refused) is used again, as the SEFAZ did not use it.
public sealed partial class FiscalService
{
    /// <summary>A product of the sale as the NF-e needs it</summary>
    private sealed class GoodsLine
    {
        public string Sku = "", Description = "", Kind = "";
        public string? Unit, Barcode, Ncm, Cest, Cfop, Csosn;
        public short Origin;
        public decimal Quantity, UnitPrice, Gross, Discount, Freight, Other;

        /// <summary>The tracking of the product (none, serial, lot) and the lots that left with the item (04 §6.3)</summary>
        public string Tracking = Stock.Tracking.None;

        public List<NfeLot> Lots = [];
    }

    /// <summary>A lot or serial number of an item, with the dates of the lot (stock_lot)</summary>
    private sealed record NfeLot(string Code, decimal Quantity, DateOnly? Expiration, DateOnly? Manufacturing);

    private sealed record SalePayment(string Kind, string Name, decimal Amount, decimal? Received, short Installments, string? Authorization,
        string? Brand);

    private sealed class Sale
    {
        /// <summary>"sales_order" or "service_order"</summary>
        public string Source = "";

        public string Code = "", Status = "", Channel = "";
        public decimal Freight, Other;
        public string? Notes;
        public bool HasTerm;
        public List<GoodsLine> Lines = [];
        public List<SalePayment> Payments = [];
        public Partner? Customer;
        public PartnerAddress? Address;

        /// <summary>The source of the nota in its notes: "Venda PV-000001", "OS OS-000001"</summary>
        public string Label => (Source == "service_order" ? "OS " : "Venda ") + Code;
    }

    private sealed record ProductFacts(string Sku, string Kind, string? Barcode, string? Ncm, string? Cest, string? Cfop, string? Csosn,
        short Origin, Guid UnitId, string Tracking);

    private async Task<Dictionary<Guid, ProductFacts>> Products(List<Guid> ids, CancellationToken ct) =>
        (await db.Sql.List<Product>($"t.id = any({ids.ToArray()})", ct: ct)).ToDictionary(p => p.Id, p => new ProductFacts(p.Sku, p.Kind,
            p.Barcode, p.Ncm, p.Cest, p.CfopDefault, p.CstCsosn, p.Origin, p.UnitId, p.Tracking));

    private static GoodsLine Line(ProductFacts p, string description, string? unit, decimal quantity, decimal price, decimal discount) => new()
    {
        Sku = p.Sku, Description = description, Kind = p.Kind, Unit = unit, Barcode = p.Barcode, Ncm = p.Ncm, Cest = p.Cest, Cfop = p.Cfop,
        Csosn = p.Csosn, Origin = p.Origin, Quantity = quantity, UnitPrice = price, Gross = Round2(quantity * price), Discount = discount,
        Tracking = p.Tracking,
    };

    /// <summary>
    /// The lots kept in each item (its lots jsonb), with the dates of the lot as stock_lot has
    /// them (those of the item when the lot is not there)
    /// </summary>
    private async Task WithLots(List<(GoodsLine Line, Guid Product, string Json)> items, CancellationToken ct)
    {
        var inputs = items.Select(x => Lots.Inputs(x.Json).OfType<LotInput>().Where(l => !string.IsNullOrWhiteSpace(l.Code)).ToList()).ToList();
        var codes = inputs.SelectMany(x => x).Select(l => l.Code!.Trim()).Distinct().ToList();
        if (codes.Count == 0)
        {
            return;
        }
        var products = items.Select(x => x.Product).Distinct().ToList();
        var known = (await db.Sql.List<StockLot>($"t.product_id = any({products.ToArray()}) and t.code = any({codes.ToArray()})", ct: ct))
            .ToDictionary(l => (l.ProductId, l.Code));
        static DateOnly? Day(string? text) =>
            DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        for (var i = 0; i < items.Count; i++)
        {
            items[i].Line.Lots = inputs[i].Select(l =>
            {
                var code = l.Code!.Trim();
                var lot = known.GetValueOrDefault((items[i].Product, code));
                return new NfeLot(code, l.Quantity ?? 1, lot?.ExpirationDate ?? Day(l.ExpirationDate),
                    lot?.ManufacturingDate ?? Day(l.ManufacturingDate));
            }).ToList();
        }
    }

    /// <summary>
    /// The rastro group of an item (04 §6.3, 11 §5): one entry per lot with its number (up to 20
    /// characters), its quantity (3 decimals) and the dates of manufacture and expiration, both
    /// required by the layout. A serial number, or a lot without both dates or with a longer
    /// number, goes in the infAdProd of the item instead ("Lote L1 (2) val. 31/12/2026", "Nº de
    /// série SN1, SN2"), so the nota still says what left.
    /// </summary>
    private static (JsonArray? Rastro, string Extra) Traceability(GoodsLine l)
    {
        var rastro = new JsonArray();
        List<string> serials = [], others = [];
        foreach (var lot in l.Lots)
        {
            if (l.Tracking == Stock.Tracking.Serial)
            {
                serials.Add(lot.Code);
            }
            else if (lot is { Expiration: { } expiration, Manufacturing: { } manufacturing } && lot.Code.Length <= 20 && rastro.Count < 500)
            {
                rastro.Add((JsonNode)new JsonObject
                {
                    ["nLote"] = lot.Code, ["qLote"] = JsonValue.Create(Math.Round(lot.Quantity, 3, MidpointRounding.AwayFromZero) + 0.000m),
                    ["dFab"] = manufacturing.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["dVal"] = expiration.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                });
            }
            else
            {
                var text = $"Lote {lot.Code} ({Number(Math.Round(lot.Quantity, 4, MidpointRounding.AwayFromZero)).ToJsonString()})";
                if (lot.Expiration is { } day)
                {
                    text += " val. " + day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                }
                others.Add(text);
            }
        }
        List<string> extra = [];
        if (serials.Count > 0)
        {
            extra.Add("Nº de série " + string.Join(", ", serials));
        }
        if (others.Count > 0)
        {
            extra.Add(string.Join("; ", others));
        }
        return (rastro.Count > 0 ? rastro : null, string.Join("; ", extra));
    }

    private async Task<Sale?> LoadSale(Guid id, CancellationToken ct)
    {
        var o = await db.Sql.Find<SalesOrder>(id, ct);
        if (o is null)
        {
            return null;
        }
        o.Items = await db.Sql.List<SalesOrderItem>($"t.sales_order_id = {id}", ct: ct);
        o.Payments = await db.Sql.List<SalesOrderPayment>($"t.sales_order_id = {id}", ct: ct);
        var sale = new Sale
        {
            Source = "sales_order", Code = o.Code, Status = o.Status, Channel = o.Channel, Freight = o.FreightAmount, Other = o.OtherAmount,
            Notes = o.Notes, HasTerm = o.PaymentTermId is not null,
        };
        var products = await Products(o.Items.Select(i => i.ProductId).ToList(), ct);
        var items = o.Items.OrderBy(i => i.Line).Select(i => (Line(products[i.ProductId], i.Description, i.UnitCode, i.Quantity, i.UnitPrice,
            i.DiscountAmount + i.ApportionedDiscount), i.ProductId, i.Lots)).ToList();
        await WithLots(items, ct);
        sale.Lines = items.Select(x => x.Item1).ToList();
        var ids = o.Payments.Select(p => p.PaymentMethodId).ToList();
        var methods = (await db.Sql.List<PaymentMethod>($"t.id = any({ids.ToArray()})", ct: ct)).ToDictionary(m => m.Id);
        sale.Payments = o.Payments.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => new SalePayment(methods[p.PaymentMethodId].Kind,
            methods[p.PaymentMethodId].Name, p.Amount, p.ReceivedAmount, p.Installments, p.AuthorizationCode, p.CardBrand)).ToList();
        if (o.CustomerId is { } customer)
        {
            (sale.Customer, sale.Address) = await CustomerOf(customer, ct);
        }
        return sale;
    }

    /// <summary>
    /// A service order as its NF-e needs it: the parts (the items of kind product) with their
    /// discounts, the share of the parts in the discount and the other expenses of the order (the
    /// rest goes with the services, as the NFS-e takes it), the payments of the delivery
    /// </summary>
    private async Task<Sale?> LoadOrder(Guid id, CancellationToken ct)
    {
        var o = await db.Sql.Find<ServiceOrder>(id, ct);
        if (o is null)
        {
            return null;
        }
        o.Items = await db.Sql.List<ServiceOrderItem>($"t.service_order_id = {id}", ct: ct);
        o.Payments = await db.Sql.List<ServiceOrderPayment>($"t.service_order_id = {id}", ct: ct);
        var paidWith = o.Payments.Select(p => p.PaymentMethodId).Distinct().ToArray();
        var paymentMethods = (await db.Sql.List<PaymentMethod>($"t.id = any({paidWith})", ct: ct)).ToDictionary(m => m.Id);
        foreach (var p in o.Payments)
        {
            p.Method = paymentMethods.GetValueOrDefault(p.PaymentMethodId);
        }
        decimal PartsShare(decimal amount)
        {
            var all = o.SubtotalProducts + o.SubtotalServices;
            return amount <= 0 || all <= 0 ? 0 : amount - Round2(amount * o.SubtotalServices / all);
        }
        var sale = new Sale
        {
            Source = "service_order", Code = o.Code, Status = o.Status, Channel = o.ServiceLocation == "in_store" ? "" : "field",
            Other = PartsShare(o.OtherAmount), Notes = o.CustomerNotes, HasTerm = o.PaymentTermId is not null,
        };
        var parts = o.Items.Where(i => i.Kind == "product").OrderBy(i => i.Line).ToList();
        var products = await Products(parts.Select(i => i.ProductId).ToList(), ct);
        var unitIds = products.Values.Select(p => p.UnitId).Distinct().ToList();
        var units = (await db.Sql.List<Unit>($"t.id = any({unitIds.ToArray()})", ct: ct)).ToDictionary(u => u.Id, u => u.Code);
        var items = parts.Select(i => (Line(products[i.ProductId], i.Description, units.GetValueOrDefault(products[i.ProductId].UnitId),
            i.Quantity, i.UnitPrice, i.DiscountAmount), i.ProductId, i.Lots)).ToList();
        await WithLots(items, ct);
        sale.Lines = items.Select(x => x.Item1).ToList();
        if (sale.Lines.Count > 0)
        {
            Apportion(PartsShare(o.DiscountAmount), sale.Lines, (l, v) => l.Discount += v);
        }
        sale.Payments = o.Payments.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => new SalePayment(p.Method?.Kind ?? "other",
            p.Method?.Name ?? "", p.Amount, p.ReceivedAmount, p.Installments, p.AuthorizationCode, p.CardBrand)).ToList();
        (sale.Customer, sale.Address) = await CustomerOf(o.CustomerId, ct);
        return sale;
    }

    private static ProblemException Unprocessable(string code, string title, string detail) => new Problem(422, code, title, detail).ToException();

    /// <summary>The barcode when it is a GTIN (8, 12, 13 or 14 digits), else SEM GTIN</summary>
    private static string Gtin(string? barcode) => Digits(barcode) is { Length: 8 or 12 or 13 or 14 } b ? b : "SEM GTIN";

    /// <summary>
    /// The CFOP of the product, or the default of the settings; the first digit follows the
    /// destination (5 within the state, 6 to another)
    /// </summary>
    private static string Cfop(GoodsLine l, FiscalSettings s, bool interstate)
    {
        var c = Digits(l.Cfop);
        if (c.Length != 4)
        {
            return interstate ? s.NfeCfopInterstate : s.NfeCfopInternal;
        }
        return interstate && c[0] == '5' ? "6" + c[1..] : !interstate && c[0] == '6' ? "5" + c[1..] : c;
    }

    /// <summary>
    /// The group of the CSOSN of the product (102 when empty); 101 and 201 need the credit rate of
    /// the Simples, which the settings do not have yet
    /// </summary>
    private static JsonObject? Icms(GoodsLine l)
    {
        var csosn = (l.Csosn ?? "").Trim();
        var group = csosn switch
        {
            "" or "102" or "103" or "300" or "400" => "ICMSSN102",
            "500" => "ICMSSN500",
            "900" => "ICMSSN900",
            _ => null,
        };
        return group is null ? null : new JsonObject { [group] = new JsonObject { ["orig"] = l.Origin, ["CSOSN"] = csosn.Length == 0 ? "102" : csosn } };
    }

    /// <summary>Splits amount between the lines by their totals; the last takes the cents</summary>
    private static void Apportion(decimal amount, List<GoodsLine> lines, Action<GoodsLine, decimal> set)
    {
        var total = lines.Sum(l => l.Gross - l.Discount);
        var given = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var share = i == lines.Count - 1 ? amount - given : total > 0 ? Round2(amount * (lines[i].Gross - lines[i].Discount) / total) : 0;
            given += share;
            set(lines[i], share);
        }
    }

    /// <summary>The code of the SEFAZ for a kind of payment method</summary>
    private static readonly Dictionary<string, string> TPag = new()
    {
        ["cash"] = "01", ["credit_card"] = "03", ["debit_card"] = "04", ["store_credit"] = "05", ["bank_slip"] = "15", ["pix"] = "17",
        ["bank_transfer"] = "18", ["voucher"] = "99", ["other"] = "99",
    };

    /// <summary>The code of a card brand, when the sale named it</summary>
    private static readonly Dictionary<string, string> TBand = new()
    {
        ["visa"] = "01", ["mastercard"] = "02", ["master"] = "02", ["amex"] = "03", ["american express"] = "03", ["sorocred"] = "04",
        ["diners"] = "05", ["elo"] = "06", ["hipercard"] = "07", ["aura"] = "08", ["cabal"] = "09",
    };

    /// <summary>
    /// The detPag of the sale: its payments as they are when they add up to the nota (the cash
    /// given and the change), else in proportion to it (a sale with services)
    /// </summary>
    private static (JsonArray List, decimal Change) PaymentsOf(Sale sale, decimal total)
    {
        if (sale.Payments.Count == 0)
        {
            return (new JsonArray(sale.HasTerm
                ? new JsonObject { ["indPag"] = 1, ["tPag"] = "05", ["vPag"] = Money(total) }
                : new JsonObject { ["indPag"] = 0, ["tPag"] = "99", ["xPag"] = "Outros", ["vPag"] = Money(total) }), 0);
        }
        var sum = sale.Payments.Sum(p => p.Amount);
        var exact = sum == total;
        var list = new JsonArray();
        decimal change = 0, given = 0;
        for (var i = 0; i < sale.Payments.Count; i++)
        {
            var p = sale.Payments[i];
            var value = p.Amount;
            if (!exact)
            {
                value = i == sale.Payments.Count - 1 ? total - given : sum > 0 ? Round2(p.Amount * total / sum) : value;
            }
            given += value;
            if (exact && p.Received is { } received && received > p.Amount)
            {
                change += received - p.Amount;
                value = received;
            }
            var code = TPag.GetValueOrDefault(p.Kind, "99");
            var pay = new JsonObject
            {
                ["indPag"] = p.Installments > 1 || p.Kind is "bank_slip" or "store_credit" ? 1 : 0, ["tPag"] = code, ["vPag"] = Money(value),
            };
            if (code == "99")
            {
                // The SEFAZ asks the name of an other method
                var name = p.Name.Trim();
                pay["xPag"] = Limit(Length(name) < 2 ? "Outros" : name, 60);
            }
            if (code is "03" or "04" or "17")
            {
                var card = new JsonObject { ["tpIntegra"] = 2 };
                if (TBand.GetValueOrDefault((p.Brand ?? "").Trim().ToLowerInvariant()) is { } brand)
                {
                    card["tBand"] = brand;
                }
                if (Blank(p.Authorization) is { } authorization)
                {
                    card["cAut"] = Limit(authorization, 128);
                }
                pay["card"] = card;
            }
            list.Add((JsonNode)pay);
        }
        return (list, change);
    }

    /// <summary>The presence of the buyer by the channel of the sale</summary>
    private static int IndPres(string channel) => channel switch { "online" => 2, "phone" => 3, "field" => 9, _ => 1 };

    /// <summary>The legal text of the Simples Nacional (LC 123, art. 23) in the notes</summary>
    private const string SimplesText = "DOCUMENTO EMITIDO POR ME OU EPP OPTANTE PELO SIMPLES NACIONAL. NÃO GERA DIREITO A CRÉDITO FISCAL DE IPI.";

    /// <summary>The name of the destinatário that the SEFAZ requires in homologação</summary>
    private const string HomologationName = "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL";

    /// <summary>The customer of the sale: required, with its CPF or CNPJ and its full address</summary>
    private static (JsonObject Dest, bool Contributor) Dest(Sale sale, string environment)
    {
        if (sale.Customer is not { } c)
        {
            throw Unprocessable("fiscal_customer_required", "Venda sem cliente",
                "A NF-e precisa de um cliente cadastrado, com CPF ou CNPJ e endereço. Informe o cliente na venda.");
        }
        var document = CnpjOf(c.Document);
        if (document.Length == 0)
        {
            throw Unprocessable("fiscal_customer_document", "Cliente sem CPF ou CNPJ",
                "Informe o CPF ou o CNPJ do cliente no cadastro para emitir a NF-e.");
        }
        var a = sale.Address;
        if (a is null || new[] { a.Street, a.District, a.City, a.CityIbgeCode, a.State }.Any(string.IsNullOrEmpty))
        {
            throw Unprocessable("fiscal_customer_address", "Cliente sem endereço completo",
                "Complete o endereço do cliente no cadastro (logradouro, bairro, cidade com o código IBGE e UF) para emitir a NF-e.");
        }
        var ie = Digits(c.StateRegistration);
        var indicator = c.IeIndicator switch { "contributor" => 1, "exempt" => 2, _ => 9 };
        if (indicator == 1 && ie.Length == 0)
        {
            throw Unprocessable("fiscal_customer_ie", "Cliente sem inscrição estadual",
                "O cliente é contribuinte do ICMS: informe a inscrição estadual no cadastro, ou mude o indicador da IE.");
        }
        var address = new JsonObject
        {
            ["xLgr"] = Limit(a.Street, 60), ["nro"] = Limit(Blank(a.Number) ?? "S/N", 60), ["xBairro"] = Limit(a.District, 60),
            ["cMun"] = a.CityIbgeCode, ["xMun"] = Limit(a.City, 60), ["UF"] = a.State, ["cPais"] = "1058", ["xPais"] = "Brasil",
        };
        if (Digits(a.ZipCode) is { Length: > 0 } zip)
        {
            address["CEP"] = zip;
        }
        if (Blank(a.Complement) is { } complement)
        {
            address["xCpl"] = Limit(complement, 60);
        }
        if (Digits(c.Phone ?? c.Mobile) is { Length: >= 10 } phone)
        {
            address["fone"] = phone;
        }
        var d = new JsonObject
        {
            ["xNome"] = environment == Homologation ? HomologationName : Limit(c.Name, 60), ["enderDest"] = address, ["indIEDest"] = indicator,
            [document.Length == 11 ? "CPF" : "CNPJ"] = document,
        };
        if (indicator == 1)
        {
            d["IE"] = ie;
        }
        if (Blank(c.Email) is { } email && Length(email) <= 60)
        {
            d["email"] = email;
        }
        return (d, indicator == 1);
    }

    private static JsonObject Zeros(params string[] names)
    {
        var o = new JsonObject();
        foreach (var name in names)
        {
            o[name] = Money(0);
        }
        return o;
    }

    /// <summary>The models of the nota of goods</summary>
    private const int ModelNfe = 55, ModelNfce = 65;

    /// <summary>The description of the first item of an NFC-e that the SEFAZ requires in homologação</summary>
    private const string HomologationItem = "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL";

    /// <summary>
    /// The presence of the buyer in an NFC-e: at the counter (1), or out of the store (5); a sale
    /// online or by phone has no NFC-e (<see cref="NfceChannels"/>)
    /// </summary>
    private static int NfcePresence(string channel) => channel == "field" ? 5 : 1;

    /// <summary>The channels of a sale that take an NFC-e: the buyer is present</summary>
    private static readonly HashSet<string> NfceChannels = ["counter", "pos", "mobile", "desktop", "field"];

    /// <summary>
    /// The consumer of an NFC-e, optional: only with its CPF or CNPJ (the name with it, the address
    /// when complete); never a contributor of the ICMS (indIEDest 9)
    /// </summary>
    private static JsonObject? NfceDest(Sale sale, string environment)
    {
        if (sale.Customer is not { } c)
        {
            return null;
        }
        var document = CnpjOf(c.Document);
        if (document.Length is not (11 or 14))
        {
            return null;
        }
        var d = new JsonObject
        {
            ["xNome"] = environment == Homologation ? HomologationName : Limit(c.Name, 60), ["indIEDest"] = 9,
            [document.Length == 11 ? "CPF" : "CNPJ"] = document,
        };
        if (sale.Address is { } a && !new[] { a.Street, a.District, a.City, a.CityIbgeCode, a.State }.Any(string.IsNullOrEmpty))
        {
            var address = new JsonObject
            {
                ["xLgr"] = Limit(a.Street, 60), ["nro"] = Limit(Blank(a.Number) ?? "S/N", 60), ["xBairro"] = Limit(a.District, 60),
                ["cMun"] = a.CityIbgeCode, ["xMun"] = Limit(a.City, 60), ["UF"] = a.State, ["cPais"] = "1058", ["xPais"] = "Brasil",
            };
            if (Digits(a.ZipCode) is { Length: > 0 } zip)
            {
                address["CEP"] = zip;
            }
            d["enderDest"] = address;
        }
        if (Blank(c.Email) is { } email && Length(email) <= 60)
        {
            d["email"] = email;
        }
        return d;
    }

    /// <summary>
    /// The body of POST /nfe (model 55) or POST /nfce (model 65, docs/11 §14) for the products of
    /// the sale; the amount is its vNF. The NFC-e is the nota of the consumer at the counter: within
    /// the state, consumidor final, the customer optional (only its CPF or CNPJ), the freight with
    /// the other expenses (modFrete 9) and the DANFE NFC-e.
    /// </summary>
    private (JsonObject Body, decimal Amount) GoodsBody(int model, Guid id, Company co, FiscalSettings s, Sale sale, int series, int number,
        DateTime now)
    {
        var nfce = model == ModelNfce;
        var environment = nfce ? s.NfceEnvironment : s.NfeEnvironment;
        JsonObject? destination;
        var contributor = false;
        if (nfce)
        {
            destination = NfceDest(sale, environment);
        }
        else
        {
            (destination, contributor) = Dest(sale, environment);
        }
        var (freight, other) = nfce ? (0m, sale.Freight + sale.Other) : (sale.Freight, sale.Other);
        var noun = nfce ? "NFC-e" : "NF-e";
        var lines = sale.Lines.Where(l => l.Kind == "product").ToList();
        if (lines.Count == 0)
        {
            throw Unprocessable("fiscal_no_products", "Sem produtos",
                (sale.Source == "service_order" ? "A OS não tem peças" : "A venda não tem produtos")
                + $": a {noun} é das mercadorias (os serviços vão na NFS-e).");
        }
        var problems = new List<string>();
        foreach (var l in lines)
        {
            if (Digits(l.Ncm).Length != 8)
            {
                problems.Add(l.Sku + ": sem NCM");
            }
            if (Icms(l) is null)
            {
                problems.Add($"{l.Sku}: CSOSN {l.Csosn} não emitido (use 102, 103, 300, 400, 500 ou 900)");
            }
        }
        if (problems.Count > 0)
        {
            throw Unprocessable("fiscal_products", "Produtos sem os dados fiscais",
                $"Complete o cadastro dos produtos para emitir a {noun}: " + string.Join("; ", problems) + ".");
        }
        Apportion(freight, lines, (l, v) => l.Freight = v);
        Apportion(other, lines, (l, v) => l.Other = v);
        var interstate = !nfce && !string.Equals(sale.Address?.State ?? "", co.State ?? "", StringComparison.OrdinalIgnoreCase);
        decimal gross = 0, discount = 0;
        var det = new JsonArray();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var unit = Limit(Blank(l.Unit) ?? "UN", 6);
            var prod = new JsonObject
            {
                ["cProd"] = Limit(l.Sku, 60), ["cEAN"] = Gtin(l.Barcode),
                ["xProd"] = nfce && i == 0 && environment == Homologation ? HomologationItem : Limit(l.Description, 120), ["NCM"] = Digits(l.Ncm),
                ["CFOP"] = Cfop(l, s, interstate), ["uCom"] = unit, ["qCom"] = Number(Math.Round(l.Quantity, 4, MidpointRounding.AwayFromZero)),
                ["vUnCom"] = Number(l.UnitPrice), ["vProd"] = Money(l.Gross), ["cEANTrib"] = Gtin(l.Barcode), ["uTrib"] = unit,
                ["qTrib"] = Number(Math.Round(l.Quantity, 4, MidpointRounding.AwayFromZero)), ["vUnTrib"] = Number(l.UnitPrice), ["indTot"] = 1,
            };
            if (Digits(l.Cest) is { Length: 7 } cest)
            {
                prod["CEST"] = cest;
            }
            if (l.Discount > 0)
            {
                prod["vDesc"] = Money(l.Discount);
            }
            if (l.Freight > 0)
            {
                prod["vFrete"] = Money(l.Freight);
            }
            if (l.Other > 0)
            {
                prod["vOutro"] = Money(l.Other);
            }
            var pis = Zeros("vBC", "pPIS", "vPIS");
            pis["CST"] = "49";
            var cofins = Zeros("vBC", "pCOFINS", "vCOFINS");
            cofins["CST"] = "49";
            var (rastro, extra) = Traceability(l);
            if (rastro is not null)
            {
                prod["rastro"] = rastro;
            }
            var item = new JsonObject
            {
                ["nItem"] = i + 1, ["prod"] = prod,
                ["imposto"] = new JsonObject
                {
                    ["ICMS"] = Icms(l), ["PIS"] = new JsonObject { ["PISOutr"] = pis }, ["COFINS"] = new JsonObject { ["COFINSOutr"] = cofins },
                },
            };
            if (extra.Length > 0)
            {
                item["infAdProd"] = Limit(extra, 500);
            }
            det.Add((JsonNode)item);
            gross += l.Gross;
            discount += l.Discount;
        }
        var total = gross - discount + freight + other;
        if (total <= 0)
        {
            throw Unprocessable("fiscal_no_products", "Sem produtos", "Os produtos não têm valor.");
        }
        var totals = Zeros("vBC", "vICMS", "vICMSDeson", "vFCP", "vBCST", "vST", "vFCPST", "vFCPSTRet", "vSeg", "vII", "vIPI", "vIPIDevol",
            "vPIS", "vCOFINS");
        totals["vProd"] = Money(gross);
        totals["vFrete"] = Money(freight);
        totals["vDesc"] = Money(discount);
        totals["vOutro"] = Money(other);
        totals["vNF"] = Money(total);
        var (presence, printing) = nfce ? (NfcePresence(sale.Channel), 4) : (IndPres(sale.Channel), 1);
        var ibge = co.CityIbgeCode ?? "";
        var ide = new JsonObject
        {
            ["cUF"] = int.Parse(ibge[..2], CultureInfo.InvariantCulture), ["natOp"] = Limit(s.NfeOperationNature, 60), ["mod"] = model,
            ["serie"] = series, ["nNF"] = number, ["dhEmi"] = Brt(now), ["tpNF"] = 1, ["idDest"] = interstate ? 2 : 1, ["cMunFG"] = ibge,
            ["tpImp"] = printing, ["tpEmis"] = 1, ["finNFe"] = 1, ["indFinal"] = contributor ? 0 : 1, ["indPres"] = presence, ["procEmi"] = 0,
            ["verProc"] = "decisao.net",
        };
        if (presence is not (1 or 5))
        {
            ide["indIntermed"] = 0;
        }
        var (detPag, change) = PaymentsOf(sale, total);
        var pag = new JsonObject { ["detPag"] = detPag };
        if (change > 0)
        {
            pag["vTroco"] = Money(change);
        }
        var notes = new List<string> { SimplesText };
        if (Blank(s.NfeAdditionalInfo) is { } info)
        {
            notes.Add(info);
        }
        if (Blank(sale.Notes) is { } text)
        {
            notes.Add(text);
        }
        notes.Add(sale.Label);
        var inf = new JsonObject
        {
            ["versao"] = "4.00", ["ide"] = ide, ["emit"] = new JsonObject { ["CNPJ"] = co.Id, ["CRT"] = Crt(co.TaxRegime) },
            ["det"] = det, ["total"] = new JsonObject { ["ICMSTot"] = totals },
            ["transp"] = new JsonObject { ["modFrete"] = freight > 0 ? 0 : 9 }, ["pag"] = pag,
            ["infAdic"] = new JsonObject { ["infCpl"] = Limit(string.Join(" | ", notes), 5000) },
        };
        if (destination is not null)
        {
            inf["dest"] = destination;
        }
        if (settings.FiscalTechCnpj.Length > 0 && settings.FiscalTechContact.Length > 0 && settings.FiscalTechEmail.Length > 0
            && settings.FiscalTechPhone.Length > 0)
        {
            inf["infRespTec"] = new JsonObject
            {
                ["CNPJ"] = settings.FiscalTechCnpj, ["xContato"] = Limit(settings.FiscalTechContact, 60),
                ["email"] = Limit(settings.FiscalTechEmail, 60), ["fone"] = Digits(settings.FiscalTechPhone),
            };
        }
        return (new JsonObject { ["ambiente"] = environment, ["referencia"] = id.ToString(), ["infNFe"] = inf }, total);
    }

    /// <summary>
    /// The number of the next NF-e (or NFC-e, kind nfce), with the settings locked: the lowest one
    /// of a rejected nota (or of one the ACBr API refused, never sent) not used since nor inutilized
    /// (docs/11 §11.4), else the next one
    /// </summary>
    private async Task<int> ReserveNumber(string tenant, FiscalSettings s, string kind, CancellationToken ct)
    {
        var nfce = kind == "nfce";
        var (model, environment) = nfce ? ((short)ModelNfce, s.NfceEnvironment) : ((short)ModelNfe, s.NfeEnvironment);
        var series = (nfce ? s.NfceSeries : s.NfeSeries).ToString(CultureInfo.InvariantCulture);
        var timeout = "[{\"codigo\": \"timeout\"}]";
        var free = await db.Sql.Rows($"""
            select d.number::int from fiscal_document d
            where d.tenant_id = {tenant} and d.kind = {kind} and d.environment = {environment} and d.series = {series}
            and (d.status = 'rejected' or (d.status = 'error' and d.acbr_id is null and not d.messages @> {timeout}::jsonb))
            and not exists (select 1 from fiscal_document o where o.tenant_id = d.tenant_id and o.kind = d.kind
                and o.environment = d.environment and o.series = d.series and o.number = d.number
                and o.status not in ('rejected', 'error'))
            and not exists (select 1 from fiscal_event e where e.tenant_id = d.tenant_id and e.kind = 'inutilization'
                and e.model = {model} and e.environment = d.environment and e.series::text = d.series
                and e.status in ('pending', 'registered') and d.number::int between e.number_start and e.number_end)
            order by d.number::int limit 1
            """, r => r.GetInt32(0), ct);
        if (free.Count > 0)
        {
            return free[0];
        }
        return (nfce, environment == Production) switch
        {
            (true, true) => s.NfceNextNumberProducao++,
            (true, false) => s.NfceNextNumberHomologacao++,
            (false, true) => s.NfeNextNumberProducao++,
            _ => s.NfeNextNumberHomologacao++,
        };
    }

    /// <summary>The codes of missing (GET /fiscal/settings) that stop an NF-e</summary>
    private static readonly Dictionary<string, string> NfeMissing = new()
    {
        ["email"] = "o e-mail da empresa", ["address"] = "o endereço completo da empresa", ["stateRegistration"] = "a inscrição estadual",
        ["taxRegime"] = "o regime Simples Nacional ou MEI", ["certificate"] = "o certificado digital",
        ["certificateExpired"] = "um certificado digital dentro da validade",
    };

    /// <summary>
    /// POST /v1/sales-orders/{id}/nfe (the products of a completed sale) and
    /// POST /v1/service-orders/{id}/nfe (the parts of a delivered order). The document: pending, or
    /// final if the ACBr API answered so.
    /// </summary>
    public Task<JsonObject> IssueNfe(string source, string tenant, Guid actor, Guid id, NfceIssueInput r, CancellationToken ct) =>
        r.Contingency is not null
            ? throw Problem.Invalid("contingency", "A contingência off-line é da NFC-e.").ToException()
            : IssueGoods(source, "nfe", tenant, actor, id, null, ct);

    /// <summary>The codes of missing that stop an NFC-e</summary>
    private static readonly Dictionary<string, string> NfceMissing = NfeMissing;

    /// <summary>
    /// POST /v1/sales-orders/{id}/nfce (docs/11 §14): the NFC-e of a completed sale at the counter,
    /// the PDV or out of the store; with contingency, the one a PDV issued off-line (§14.6)
    /// </summary>
    public Task<JsonObject> IssueNfce(string tenant, Guid actor, Guid id, NfceIssueInput r, CancellationToken ct) =>
        IssueGoods("sales_order", "nfce", tenant, actor, id, r.Contingency, ct);

    /// <summary>
    /// Issues the nota of goods (kind nfe or nfce) of a source. A sale has one of them alive: an
    /// NF-e or an NFC-e.
    /// </summary>
    private async Task<JsonObject> IssueGoods(string source, string kind, string tenant, Guid actor, Guid id, NfceContingencyInput? offline,
        CancellationToken ct)
    {
        var order = source == "service_order";
        var nfce = kind == "nfce";
        var (noun, model, stops) = nfce ? ("NFC-e", ModelNfce, NfceMissing) : ("NF-e", ModelNfe, NfeMissing);
        // The sale or the order of another company is not found, before anything else is said
        if (!(order ? await db.Sql.Exists<ServiceOrder>($"t.id = {id}", ct) : await db.Sql.Exists<SalesOrder>($"t.id = {id}", ct)))
        {
            throw Problem.NotFound().ToException();
        }
        acbr.Require();
        var co = await CompanyOf(tenant, ct);
        var settled = await Load(tenant, ct);
        RequireReady(nfce ? settled.NfceEnabled : settled.NfeEnabled, noun, "emitir a " + noun, co, settled, stops);
        await Synced(tenant, actor, ct);
        var exists = order ? "A OS já tem uma NF-e emitida ou em processamento." : "A venda já tem uma NF-e emitida ou em processamento.";
        var doc = Ids.New();
        await using (var write = await writes.Begin(tenant, actor, ct))
        {
            var now = Clock.Now();
            // The settings locked: the numbers of two NF-e at the same time do not clash
            var s = await Locked(tenant, ct);
            var sale = (order ? await LoadOrder(id, ct) : await LoadSale(id, ct)) ?? throw Problem.NotFound().ToException();
            if (sale.Status != (order ? "delivered" : "completed"))
            {
                throw DocumentNumbers.InvalidStatus(sale.Status, $"emitir a {noun} de");
            }
            if (nfce && !NfceChannels.Contains(sale.Channel))
            {
                throw Unprocessable("fiscal_nfce_channel", "Venda não presencial",
                    "A NFC-e é da venda com o consumidor presente (balcão, PDV ou fora da loja): emita a NF-e desta venda.");
            }
            // One nota of goods per sale: an NF-e or an NFC-e
            var live = (await db.Sql.First<FiscalDocument>($"t.source_type = {source} and t.source_id = {id} and t.kind in ('nfe', 'nfce') and t.status in ({Pending}, {Authorized}, {Cancelling})", ct: ct))?.Kind;
            if (live == "nfe" || (live is not null && !nfce))
            {
                throw Problem.Conflict("fiscal_document_exists", exists).ToException();
            }
            if (live == "nfce")
            {
                throw Problem.Conflict("fiscal_document_exists", "A venda já tem uma NFC-e emitida ou em processamento.").ToException();
            }
            await FiscalLimits.CheckPlan(db, tenant, now, ct);
            var (series, environment) = nfce ? (s.NfceSeries, s.NfceEnvironment) : (s.NfeSeries, s.NfeEnvironment);
            // The NFC-e off-line of a PDV (docs/11 §14.6): its series, number and key; issued again
            // after a rejection, the same ones, as printed
            ContingencyNote? cont = null;
            if (nfce && offline is not null)
            {
                cont = await ReadContingency(tenant, co, offline, now, ct);
            }
            else if (nfce)
            {
                cont = await LastContingency(tenant, id, ct);
            }
            int number;
            var issued = now;
            if (cont is not null)
            {
                var (contSeries, contNumber) = (cont.Series, cont.Number);
                var inutilized = await db.Sql.Exists<FiscalEvent>($"""
                    t.kind = 'inutilization' and t.model = {(short)ModelNfce} and t.environment = {environment} and t.series = {contSeries}
                    and t.status in ('pending', 'registered') and t.number_start <= {contNumber} and {contNumber} <= t.number_end
                    """, ct);
                if (inutilized)
                {
                    throw Unprocessable("fiscal_number_inutilized", "Número inutilizado", $"O número {cont.Number} da série {cont.Series} foi inutilizado.");
                }
                (_, cont.ConsultUrl) = await StationUrls(tenant, environment, ct);
                if (cont.ConsultUrl.Length == 0)
                {
                    cont.ConsultUrl = null;
                }
                (series, number, issued) = ((short)cont.Series, cont.Number, cont.IssuedAt);
            }
            else
            {
                number = await ReserveNumber(tenant, s, kind, ct);
            }
            var (body, amount) = GoodsBody(model, doc, co, s, sale, series, number, issued);
            if (cont is not null)
            {
                InContingency(body, cont);
            }
            // The next number taken (or not) by ReserveNumber
            await db.Sql.Update(s, ct);
            var note = new FiscalDocument
            {
                Id = doc, Kind = kind, Environment = environment, SourceType = source, SourceId = id, SourceCode = sale.Code,
                Status = Pending, Series = series.ToString(CultureInfo.InvariantCulture),
                Number = number.ToString(CultureInfo.InvariantCulture), CustomerName = sale.Customer?.Name, Amount = amount,
                Request = body.ToJsonString(Plain), NextCheckAt = now, AccessKey = cont?.AccessKey,
                Contingency = cont is null ? null : Common.Json.JsonConventions.Serialize(cont, Plain),
            };
            if (cont is not null)
            {
                await Insert(write, note, Problem.Conflict("fiscal_number_used", $"O número {cont.Number} da série {cont.Series} já tem outra NFC-e."), ct);
            }
            else
            {
                await Insert(write, note, exists, ct);
            }
        }
        return View(await Check(false, tenant, doc, actor, DateTime.UtcNow, ct));
    }

    // ---- following an NF-e

    private static string NfeStatus(string status) => status switch
    {
        "autorizado" or "encerrado" => Authorized,
        "rejeitado" => Rejected,
        "denegado" => Denied,
        "cancelado" => Cancelled,
        "erro" => Failed,
        _ => Pending,
    };

    private static void Apply(FiscalNote d, AcbrNfe n, DateTime now)
    {
        if (n.Id.Length > 0)
        {
            d.AcbrId = n.Id;
        }
        var before = d.Status;
        d.Status = NfeStatus(n.Status);
        if (n.Key.Length > 0)
        {
            d.AccessKey = n.Key;
        }
        if (n.Series > 0)
        {
            d.Series = n.Series.ToString(CultureInfo.InvariantCulture);
        }
        if (n.Number > 0)
        {
            d.Number = n.Number.ToString(CultureInfo.InvariantCulture);
        }
        d.IssuedAt = Instant(n.IssuedAt) ?? d.IssuedAt;
        if (n.Authorization?.Messages() is { Count: > 0 } messages)
        {
            d.Messages = Say(messages);
        }
        Stamp(d, before, now);
        // Authorized with another key than the one printed off-line: the DANFE is printed again
        if (d.Status == Authorized && before != Authorized && n.Key.Length > 0 && ContingencyOf(d.Contingency) is { } cont && n.Key != cont.AccessKey)
        {
            d.Messages = Say([.. Said(d.Messages), ContingencyKeyMessage()]);
        }
    }

    private static void Apply(FiscalNote d, AcbrEvent e, DateTime now)
    {
        if (e.Messages() is { Count: > 0 } messages)
        {
            d.Messages = Say(messages);
        }
        Cancellation(d, e.Status is "registrado", e.Status is "rejeitado" or "erro", now);
    }

    /// <summary>The check of an NF-e (or NFC-e): the first sending, the nota, its cancellation</summary>
    private async Task CheckNfe(FiscalNote d, DateTime now, CancellationToken ct)
    {
        if (d.Status == Pending && d.AcbrId is null)
        {
            Apply(d, await acbr.IssueNfe(d.Kind, JsonNode.Parse(d.Request)!, ct), now);
        }
        else if (d.Status == Pending)
        {
            Apply(d, await acbr.Nfe(d.Kind, d.AcbrId!, ct), now);
        }
        else
        {
            Apply(d, await acbr.NfeCancellation(d.Kind, d.AcbrId!, ct), now);
        }
    }
}
