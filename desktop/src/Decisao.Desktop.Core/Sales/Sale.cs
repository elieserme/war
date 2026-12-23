using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Stock;
using Decisao.Desktop.Core.Sync;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.Sales;

public sealed record SaleItem(string ProductId, string Name, string Sku, long Quantity, long UnitPrice, long DiscountPercent,
    bool AllowFraction)
{
    /// <summary>none, serial or lot (docs/04 §6.3).</summary>
    public string Tracking { get; init; } = "none";
    /// <summary>The lots or serial numbers that leave (a tracked product).</summary>
    public IReadOnlyList<LotEntry> Lots { get; init; } = [];
    /// <summary>What is wrong with the lots, or null (a product without tracking: null).</summary>
    public string? LotsProblem => Stock.Lots.Problem(Tracking, Quantity, Lots);
}

public sealed record SalePayment(string MethodId, string MethodName, long Amount, long Received, int Installments)
{
    public string Id { get; } = UuidV7.New();
}

public sealed record PaymentMethod(string Id, string Name, string Kind, bool AllowsChange, int MaxInstallments);

public sealed record ProductInfo(string Id, string Name, string Sku, string Barcode, string CategoryId, long Price, bool Promo,
    bool AllowFraction, bool ControlsStock, long Available, string Tracking = "none");

public sealed record CustomerInfo(string Id, string Name, string Document)
{
    public static readonly CustomerInfo None = new("", "", "");
}

public sealed record CategoryInfo(string Id, string Name);

public sealed record SavedSale(string Id, string Code, long Total, long Change)
{
    public List<string>? SignedLines { get; init; }
    /// <summary>The NFC-e issued off-line with the sale (contingência), or null.</summary>
    public ContingencyNote? Offline { get; init; }
}

/// <summary>
/// The sale at the counter (docs/12 §4.1): the items, the customer, the discount and the payments,
/// priced from what the sync brought down.
/// </summary>
public sealed class SaleDraft
{
    readonly List<SaleItem> items = [];
    readonly List<SalePayment> payments = [];

    public IReadOnlyList<SaleItem> Items => items;
    public IReadOnlyList<SalePayment> Payments => payments;
    public PaymentPlan? Plan { get; private set; }

    public void ApplyPlan(PaymentPlan? plan)
    {
        if (plan != null && (Remaining != 0 || Customer.Id.Length == 0 ||
            !payments.Any(p => p.Id == plan.PaymentId && p.Amount == plan.Dues.Sum(x => x.Amount))))
            throw new InvalidOperationException("Confira o cliente e o saldo do parcelamento.");
        Plan = plan;
    }
    public CustomerInfo Customer { get; set; } = CustomerInfo.None;
    public GeneralDiscount DiscountMode { get; set; } = GeneralDiscount.Amount;
    /// <summary>Cents (Amount) or hundredths of a point (Percent).</summary>
    public long Discount { get; set; }
    /// <summary>A manager's approval of the discount (POST /v1/auth/verify-approval): 5 minutes, sent with the sale.</summary>
    public string ApprovalToken { get; set; } = "";
    public string ApproverName { get; set; } = "";
    public DateTimeOffset ApprovalExpiresAt { get; set; }

    /// <summary>An approval still good for the sale to reach the API (a minute of margin).</summary>
    public bool Approved(DateTimeOffset now) => ApprovalToken.Length > 0 && ApprovalExpiresAt > now.AddMinutes(1);
    public int Count => items.Count;
    public SaleItem this[int index] => items[index];

    public void Clear()
    {
        items.Clear();
        ClearPayments();
        Customer = CustomerInfo.None;
        DiscountMode = GeneralDiscount.Amount;
        Discount = 0;
        ApprovalToken = "";
        ApproverName = "";
    }

    /// <summary>One more of the same line (one without its own discount), or a new line.</summary>
    public void Add(ProductInfo product, long quantity = 10000)
    {
        var i = items.FindIndex(x => x.ProductId == product.Id && x.DiscountPercent == 0);
        if (i >= 0)
            items[i] = items[i] with { Quantity = items[i].Quantity + quantity };
        else
            items.Add(new SaleItem(product.Id, product.Name, product.Sku, quantity, product.Price, 0, product.AllowFraction)
            {
                Tracking = product.ControlsStock ? product.Tracking : "none",
            });
    }

    /// <summary>
    /// A lot or serial number read (docs/04 §6.3): one more of its product, with the code in the lots
    /// of the line. A serial number already in the sale changes nothing. The index of the line.
    /// </summary>
    public int AddWithLot(ProductInfo product, string code)
    {
        var serialThere = items.FindIndex(x => x.ProductId == product.Id && product.Tracking == Stock.Lots.Serial &&
            x.Lots.Any(l => string.Equals(l.Code, code.Trim(), StringComparison.OrdinalIgnoreCase)));
        if (serialThere >= 0)
            return serialThere;
        Add(product);
        var i = items.FindIndex(x => x.ProductId == product.Id && x.DiscountPercent == 0);
        items[i] = items[i] with { Tracking = product.Tracking, Lots = Stock.Lots.Add(items[i].Lots, code, product.Tracking) };
        return i;
    }

    public void SetLots(int index, IReadOnlyList<LotEntry> lots) => items[index] = items[index] with { Lots = lots };

    /// <summary>The lines of tracked products whose lots are not right: "name: problem".</summary>
    public List<string> LotProblems() => items.Where(x => x.LotsProblem is not null).Select(x => $"{x.Name}: {x.LotsProblem}").ToList();

    public void SetQuantity(int index, long quantity)
    {
        if (quantity <= 0)
        {
            Remove(index);
            return;
        }
        // A product sold by the unit takes whole quantities only
        if (!items[index].AllowFraction)
            quantity = quantity / 10000 * 10000;
        if (quantity <= 0)
            quantity = 10000;
        items[index] = items[index] with { Quantity = quantity };
    }

    public void SetLineDiscount(int index, long percent) =>
        items[index] = items[index] with { DiscountPercent = Math.Clamp(percent, 0, 10000) };

    public void Remove(int index) => items.RemoveAt(index);

    public Totals Totals() =>
        ComputeTotals(items.Select(x => new LineValues(x.Quantity, x.UnitPrice, x.DiscountPercent)).ToArray(), DiscountMode, Discount);

    public void AddPayment(PaymentMethod method, long amount, long received, int installments = 1)
    {
        // Only a method that gives change takes more than its amount (rowsToPayments of the frontend)
        var takes = method.AllowsChange && received > amount ? received : 0;
        installments = Math.Max(1, installments);
        if (method.MaxInstallments > 0)
            installments = Math.Min(installments, method.MaxInstallments);
        Plan = null;
        payments.Add(new SalePayment(method.Id, method.Name, amount, takes, installments));
    }

    public void RemovePayment(int index) { Plan = null; payments.RemoveAt(index); }

    public void ClearPayments() { Plan = null; payments.Clear(); }

    public long Paid => payments.Sum(p => p.Amount);

    public long Remaining => Totals().Total - Paid;

    public long Change => payments.Where(p => p.Received > p.Amount).Sum(p => p.Received - p.Amount);

    /// <summary>The body of POST /sales-orders.</summary>
    public JsonObject Body(string id, string storeId, DateTimeOffset offlineAt)
    {
        var lines = new JsonArray();
        foreach (var item in items)
        {
            var line = new JsonObject
            {
                ["productId"] = item.ProductId,
                ["quantity"] = QuantityText(item.Quantity),
                ["unitPrice"] = MoneyText(item.UnitPrice),
                ["discountPercent"] = PercentText(item.DiscountPercent),
                ["notes"] = null,
            };
            // The lots given go with the item; a sale sent later (offlineAt) may go without them (docs/04 §6.3)
            if (Stock.Lots.Tracked(item.Tracking) && item.Lots.Count > 0)
                line["lots"] = Stock.Lots.Body(item.Lots, item.Tracking);
            lines.Add(line);
        }
        var pays = new JsonArray();
        foreach (var p in payments)
            pays.Add(new JsonObject
            {
                ["id"] = p.Id,
                ["paymentMethodId"] = p.MethodId,
                ["amount"] = MoneyText(p.Amount),
                ["installments"] = p.Installments,
                ["receivedAmount"] = p.Received > 0 ? MoneyText(p.Received) : null,
            });
        var body = new JsonObject
        {
            ["id"] = id,
            ["channel"] = "desktop",
            ["storeId"] = storeId,
            ["customerId"] = Customer.Id.Length > 0 ? Customer.Id : null,
            ["items"] = lines,
            ["discountPercent"] = DiscountMode == GeneralDiscount.Percent ? PercentText(Discount) : "0.00",
            ["generalDiscountAmount"] = DiscountMode == GeneralDiscount.Percent ? "0.00" : MoneyText(Discount),
            ["freightAmount"] = "0.00",
            ["otherAmount"] = "0.00",
            ["offlineAt"] = Json.Iso(offlineAt),
            ["complete"] = true,
            ["payments"] = pays,
        };
        if (Plan is { } plan)
        {
            if (PaymentPlan.IssueDate(offlineAt) != plan.Day)
                throw new InvalidOperationException("A data mudou. Confira novamente os vencimentos.");
            var credit = pays.Single(p => p.Str("id") == plan.PaymentId)!;
            credit["installments"] = plan.Dues.Length;
            credit["schedule"] = plan.Schedule();
            body["conditions"] = new JsonObject { ["paymentTermId"] = plan.TermId };
        }
        if (ApprovalToken.Length > 0)
            body["approvalToken"] = ApprovalToken;
        return body;
    }
}

/// <summary>
/// What the sale reads from the local tables and how it is saved: here first, online or not: the
/// sale, its place in the queue, a provisional code (D&lt;station&gt;-&lt;n&gt;) and the stock taken from
/// the local balance, in one transaction. The sync sends it (POST /sales-orders with the id of here,
/// channel desktop, offlineAt and complete), and the answer of the API (the final code) replaces it.
/// </summary>
public static class SaleStore
{
    /// <summary>The price of a product now: the promotion within its dates, else the sale price.</summary>
    public static long CurrentPrice(JsonNode product, DateTimeOffset now, out bool promo)
    {
        promo = product.Str("promoPrice").Length > 0;
        if (promo && Json.Instant(product.Str("promoStartsAt")) is { } starts && starts > now)
            promo = false;
        if (promo && Json.Instant(product.Str("promoEndsAt")) is { } ends && ends < now)
            promo = false;
        return ParseMoney(product.Str(promo ? "promoPrice" : "salePrice"));
    }

    /// <summary>For LIKE ... ESCAPE '!'.</summary>
    internal static string Escaped(string text) => text.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    /// <summary>The pattern of a search that contains the text, for fold(column) LIKE ... ESCAPE '!': without case nor accents.</summary>
    internal static string Pattern(string text) => "%" + Escaped(Fold.Text(text.Trim())) + "%";

    const string ProductSelect = "SELECT p.id, p.name, p.sku, p.barcode, p.category_id, p.json, " +
        "(SELECT b.available FROM stock_balance b JOIN warehouse w ON w.id = b.warehouse_id " +
        " WHERE b.product_id = p.id AND w.store_id = $store ORDER BY w.is_default DESC LIMIT 1) AS available " +
        "FROM product p WHERE p.active = 1 ";

    static ProductInfo ReadProduct(System.Data.Common.DbDataReader r)
    {
        var data = Json.Parse(r.GetString(5));
        var price = CurrentPrice(data, DateTimeOffset.Now, out var promo);
        return new ProductInfo(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2),
            r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4), price, promo, data.Bool("allowFraction"),
            data.Bool("controlsStock", true) && (data.Str("kind") is "" or "product"),
            r.IsDBNull(6) ? 0 : ParseQuantity(r.GetString(6)), Lots.TrackingOf(data));
    }

    /// <summary>The products to sell: active, by name, SKU or barcode (text empty: all of the category), with
    /// the stock available in the store.</summary>
    public static List<ProductInfo> FindProducts(LocalDb db, string text, string categoryId, string storeId, int limit = 60)
    {
        var sql = ProductSelect;
        text = text.Trim();
        if (text.Length > 0)
            sql += "AND (fold(p.name) LIKE $text ESCAPE '!' OR fold(p.sku) LIKE $text ESCAPE '!' OR p.barcode = $code) ";
        if (categoryId.Length > 0)
            sql += "AND p.category_id = $category ";
        sql += "ORDER BY p.name COLLATE NOCASE LIMIT $limit";
        return db.Rows(sql, ReadProduct, "store", storeId, "text", Pattern(text), "code", text,
            "category", categoryId, "limit", limit);
    }

    /// <summary>The one product of an exact barcode or SKU (what a reader types), or null.</summary>
    /// <summary>The product of an id (the one of a lot read), or null.</summary>
    public static ProductInfo? ProductById(LocalDb db, string id, string storeId) =>
        db.Rows(ProductSelect + "AND p.id = $id", ReadProduct, "store", storeId, "id", id).FirstOrDefault();

    public static ProductInfo? ProductByCode(LocalDb db, string code, string storeId) =>
        db.Rows(ProductSelect + "AND (p.barcode = $code OR p.sku = $code) ORDER BY p.barcode = $code DESC LIMIT 1", ReadProduct,
            "store", storeId, "code", code.Trim()).FirstOrDefault();

    public static List<CustomerInfo> FindCustomers(LocalDb db, string text, int limit = 30)
    {
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        return db.Rows("SELECT id, name, document FROM partner WHERE active = 1 AND (fold(name) LIKE $text ESCAPE '!' " +
            "OR ($digits <> '' AND document LIKE $digits || '%')) ORDER BY name COLLATE NOCASE LIMIT $limit",
            r => new CustomerInfo(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2)),
            "text", Pattern(text), "digits", digits, "limit", limit);
    }

    /// <summary>The active categories that have a product to sell, by name.</summary>
    public static List<CategoryInfo> Categories(LocalDb db) =>
        db.Rows("SELECT c.id, c.name FROM category c WHERE c.active = 1 AND EXISTS " +
            "(SELECT 1 FROM product p WHERE p.category_id = c.id AND p.active = 1) ORDER BY c.name COLLATE NOCASE",
            r => new CategoryInfo(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));

    /// <summary>The methods of the PDV, in their order.</summary>
    public static List<PaymentMethod> PosPaymentMethods(LocalDb db) =>
        db.Rows("SELECT id, name, kind, json FROM payment_method WHERE active = 1 AND available_in_pos = 1 " +
            "ORDER BY json_extract(json, '$.sortOrder'), name COLLATE NOCASE", r =>
            {
                var data = Json.Parse(r.GetString(3));
                return new PaymentMethod(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2),
                    data.Bool("allowsChange"), data.Int("maxInstallments", 1));
            });

    /// <summary>The open cash session of the operator in the store, or "".</summary>
    public static string OpenCashSession(LocalDb db, string storeId, string operatorId) =>
        db.Scalar("SELECT id FROM cash_session WHERE store_id = $store AND operator_id = $operator AND status = 'open' " +
            "ORDER BY json_extract(json, '$.openedAt') DESC LIMIT 1", "store", storeId, "operator", operatorId) ?? "";

    /// <summary>Opens the cash of the operator in the store on the API (online only: docs/12 §4.1) and keeps the
    /// session here, so the sales start at once; the cash account is the one of the store, or one of the company.</summary>
    public static async Task<string> OpenCashAsync(LocalDb db, ApiClient api, string storeId, long opening, CancellationToken ct = default)
    {
        var account = "";
        if (await api.GetAsync("/financial-accounts?kind=cash&active=true&size=100", ct).ConfigureAwait(false) is JsonArray accounts)
            foreach (var row in accounts)
            {
                // The account of this store wins over one of the company (storeId null)
                var store = row.Str("storeId");
                if (store.Length > 0)
                {
                    if (store == storeId)
                    {
                        account = row.Str("id");
                        break;
                    }
                }
                else if (account.Length == 0)
                    account = row.Str("id");
            }
        if (account.Length == 0)
            throw new InvalidOperationException("A empresa não tem conta do tipo caixa: cadastre uma em Financeiro > Contas.");
        var answer = await api.PostAsync("/cash-sessions/open", new JsonObject
        {
            ["storeId"] = storeId, ["financialAccountId"] = account, ["openingAmount"] = MoneyText(opening),
        }, ct: ct).ConfigureAwait(false) as JsonObject ?? throw new FormatException("A API não devolveu a sessão de caixa.");
        new MirrorWriter(db).Upsert("cash_session", answer);
        return answer.Str("id");
    }

    /// <summary>The stock the sale takes from the default warehouse of the store, until the sync brings the balance of the API.</summary>
    internal static void TakeStock(LocalDb db, IEnumerable<(string ProductId, long Quantity)> items, string storeId)
    {
        foreach (var item in items)
        {
            var rows = db.Rows("SELECT b.id, b.quantity, b.available, b.json, p.json FROM stock_balance b " +
                "JOIN warehouse w ON w.id = b.warehouse_id JOIN product p ON p.id = b.product_id " +
                "WHERE b.product_id = $product AND w.store_id = $store ORDER BY w.is_default DESC LIMIT 1",
                r => (Id: r.GetString(0), Quantity: r.IsDBNull(1) ? "0" : r.GetString(1), Available: r.IsDBNull(2) ? "0" : r.GetString(2),
                    Json: r.GetString(3), Product: r.GetString(4)),
                "product", item.ProductId, "store", storeId);
            if (rows.Count == 0)
                continue;
            var row = rows[0];
            var product = Json.Parse(row.Product);
            if (!product.Bool("controlsStock", true) || product.Str("kind") is not ("" or "product"))
                continue;
            var quantity = QuantityText(ParseQuantity(row.Quantity) - item.Quantity);
            var available = QuantityText(ParseQuantity(row.Available) - item.Quantity);
            var data = Json.Parse(row.Json);
            data["quantity"] = quantity;
            data["available"] = available;
            db.Execute("UPDATE stock_balance SET quantity = $q, available = $a, json = $json WHERE id = $id",
                "q", quantity, "a", available, "json", data.ToJsonString(), "id", row.Id);
        }
    }

    /// <summary>The products of the sale that take more than the store has (the default warehouse, as the
    /// sync last brought it, less the sales not sent yet): their names. Empty when the company allows
    /// negative stock (CompanySettings.AllowNegativeStock) is the caller's test.</summary>
    public static List<string> Shortages(LocalDb db, SaleDraft draft, string storeId)
    {
        var names = new List<string>();
        foreach (var group in draft.Items.GroupBy(i => i.ProductId))
        {
            var rows = db.Rows(ProductSelect + "AND p.id = $id", ReadProduct, "store", storeId, "id", group.Key);
            if (rows.Count == 0 || !rows[0].ControlsStock)
                continue;
            if (group.Sum(i => i.Quantity) > rows[0].Available)
                names.Add(rows[0].Name);
        }
        return names;
    }

    /// <summary>Saves the sale and queues it; station is the number of this computer (two digits).</summary>
    /// <param name="nfce">The NFC-e of the sale is asked too, after it in the queue (docs/12 §4.4).</param>
    /// <summary>
    /// Saves the sale and puts it in the queue; with <paramref name="nfce"/>, its NFC-e after it: online, or in
    /// contingência off-line when <paramref name="offline"/> is given (the PDV and the signature of the
    /// certificate, <see cref="NfceContingency.Issue"/>).
    /// </summary>
    public static SavedSale Save(LocalDb db, SaleDraft draft, string storeId, string station, bool nfce = false,
        (NfceStation Station, Func<string, string> Sign)? offline = null, bool disconnected = false,
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null)
    {
        if (draft.Count == 0)
            throw new InvalidOperationException("A venda não tem itens.");
        var totals = draft.Totals();
        if (draft.Remaining != 0)
            throw new InvalidOperationException("Os pagamentos não fecham o total da venda.");
        var fiscalSetup = nfce ? SignedNfce.Setup(db) : null;
        if (nfce && draft.Plan != null && fiscalSetup == null)
            throw new InvalidOperationException("O parcelamento por condição requer o perfil fiscal de NFC-e SP.");
        var at = DateTimeOffset.Now;
        var id = UuidV7.New();
        var change = draft.Change;
        var body = draft.Body(id, storeId, at);
        var day = (draft.Plan?.Day ?? DateOnly.FromDateTime(at.DateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return db.InTransaction(() =>
        {
            var code = $"D{station}-{db.NextSequence("sale_number"):000000}";
            // The local record, as the screens read it until the API answers
            var local = (JsonObject)body.DeepClone();
            local.Remove("complete");
            local.Remove("approvalToken");
            local["code"] = code;
            local["status"] = "completed";
            local["issueDate"] = day;
            local["subtotal"] = MoneyText(totals.Subtotal);
            local["discountAmount"] = MoneyText(totals.Discount);
            local["total"] = MoneyText(totals.Total);
            local["changeAmount"] = MoneyText(change);
            local["customerName"] = draft.Customer.Name;
            local["provisional"] = true;
            if (draft.Plan is { } plan)
            {
                local["scheduleApplied"] = true;
                local["schedule"] = plan.Schedule();
            }
            db.Execute("INSERT INTO sales_order (id, code, status, store_id, customer_id, issue_date, total, stock_review, json) " +
                "VALUES ($id, $code, 'completed', $store, $customer, $day, $total, 0, $json)",
                "id", id, "code", code, "store", storeId, "customer", draft.Customer.Id.Length > 0 ? draft.Customer.Id : null,
                "day", day, "total", MoneyText(totals.Total), "json", local.ToJsonString());
            TakeStock(db, draft.Items.Select(item => (item.ProductId, item.Quantity)), storeId);
            body["provisionalCode"] = code;
            SyncEngine.Enqueue(db, "sales_order", id, body);
            ContingencyNote? note = null;
            if (fiscalSetup is { } setup)
                return new SavedSale(id, code, totals.Total, change)
                {
                    SignedLines = SignedNfce.Save(db, setup, storeId, id, draft, at, disconnected, certificate)
                };
            if (nfce && offline is var (pdv, sign))
                note = NfceContingency.Issue(db, pdv, sign, id, totals.Total, draft.Customer.Document, at);
            else if (nfce)
                Nfce.Enqueue(db, id);
            return new SavedSale(id, code, totals.Total, change) { Offline = note };
        });
    }
}
