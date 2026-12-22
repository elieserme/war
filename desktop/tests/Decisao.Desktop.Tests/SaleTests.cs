using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.ServiceOrders;
using Decisao.Desktop.Core.Sync;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Tests;

public class SaleTests : IDisposable
{
    readonly TempDir dir = new();
    readonly LocalDb db;
    static readonly PaymentMethod Cash = new("m1", "Dinheiro", "cash", true, 1);
    static readonly PaymentMethod Card = new("m2", "Crédito", "credit_card", false, 6);

    public SaleTests() => db = Fixtures.SaleDb(dir);

    public void Dispose()
    {
        db.Dispose();
        dir.Dispose();
    }

    ProductInfo Coffee => SaleStore.ProductByCode(db, "7891000100103", "s1")!;

    [Fact]
    public void ThePromotionCountsWithinItsDates()
    {
        var p = Json.Parse("""{"salePrice":"10.00","promoPrice":"8.00","promoStartsAt":"2026-11-10T00:00:00Z","promoEndsAt":"2026-11-30T23:59:59Z"}""");
        var at = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(800, SaleStore.CurrentPrice(p, at, out var promo));
        Assert.True(promo);
        Assert.Equal(1000, SaleStore.CurrentPrice(p, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), out _));
        Assert.Equal(1000, SaleStore.CurrentPrice(p, new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), out _));
        Assert.Equal(800, SaleStore.CurrentPrice(Json.Parse("""{"salePrice":"10.00","promoPrice":"8.00"}"""), at, out _));
        Assert.Equal(1000, SaleStore.CurrentPrice(Json.Parse("""{"salePrice":"10.00","promoPrice":null}"""), at, out promo));
        Assert.False(promo);
    }

    [Fact]
    public void TheDraftAddsAndPays()
    {
        var draft = new SaleDraft();
        draft.Add(Coffee);
        draft.Add(Coffee);
        Assert.Equal(1, draft.Count);
        Assert.Equal(20000, draft[0].Quantity);
        // By the unit: a fraction is cut; by the kilo it is kept
        draft.SetQuantity(0, ParseQuantity("2,7"));
        Assert.Equal(20000, draft[0].Quantity);
        var cheese = SaleStore.ProductByCode(db, "QUEIJO", "s1")!;
        draft.Add(cheese, ParseQuantity("0,350"));
        Assert.Equal(3500, draft[1].Quantity);
        // 2 x 18,90 + 0,35 x 49,90 = 37,80 + 17,47 = 55,27
        Assert.Equal("55.27", MoneyText(draft.Totals().Total));
        draft.Discount = ParseMoney("5,27");
        Assert.Equal("50.00", MoneyText(draft.Totals().Total));
        // R$ 20,00 on the card, R$ 30,00 in cash out of R$ 50,00 handed over
        draft.AddPayment(Card, 2000, 5000, 3);
        Assert.Equal(0, draft.Payments[0].Received);
        Assert.Equal(3, draft.Payments[0].Installments);
        draft.AddPayment(Cash, 3000, 5000);
        Assert.Equal(0, draft.Remaining);
        Assert.Equal(2000, draft.Change);
        draft.RemovePayment(1);
        Assert.Equal(3000, draft.Remaining);
        draft.SetQuantity(0, 0);
        Assert.Equal(1, draft.Count);
    }

    [Fact]
    public void TheBodyIsWhatTheApiTakes()
    {
        var draft = new SaleDraft { Customer = new CustomerInfo("c1", "Maria", ""), DiscountMode = GeneralDiscount.Percent, Discount = 500 };
        draft.Add(Coffee);
        draft.SetLineDiscount(0, 1000);
        draft.AddPayment(Cash, draft.Totals().Total, 2000);
        var body = draft.Body("o1", "s1", new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.FromHours(-3)));
        Assert.Equal("o1", body.Str("id"));
        Assert.Equal("desktop", body.Str("channel"));
        Assert.Equal("c1", body.Str("customerId"));
        Assert.Equal("5.00", body.Str("discountPercent"));
        Assert.Equal("0.00", body.Str("generalDiscountAmount"));
        Assert.Equal("2026-11-24T13:00:00Z", body.Str("offlineAt"));
        Assert.True(body.Bool("complete"));
        var item = body.Array("items")![0];
        Assert.Equal(("p1", "1.0000", "18.90", "10.00"), (item.Str("productId"), item.Str("quantity"), item.Str("unitPrice"), item.Str("discountPercent")));
        var pay = body.Array("payments")![0];
        // 18,90 - 10% = 17,01; - 5% = 16,16
        Assert.Equal(("16.16", "20.00", 1), (pay.Str("amount"), pay.Str("receivedAmount"), pay.Int("installments")));
    }

    [Fact]
    public void ReviewedMixedPaymentSurvivesTheQueueAndChangesOfDayRequireReview()
    {
        var mirror = new MirrorWriter(db);
        var rule = Json.Parse("""
            {"id":"01990be2-3260-77b4-805a-144d9ffe7392","name":"15/45","active":true,
             "installments":[{"days":15,"percent":25},{"days":45,"percent":75}]}
            """).AsObject();
        Assert.True(mirror.Upsert("payment_term", rule));
        var term = Assert.Single(PaymentTerm.Active(db));
        var draft = new SaleDraft { Customer = new CustomerInfo("c1", "Teste", "") };
        draft.Add(Coffee);
        var credit = new PaymentMethod("m3", "Crediário", "store_credit", false, 2);
        var dialog = new Decisao.Desktop.ViewModels.PaymentViewModel(draft, [Cash, credit], [term]);
        dialog.AmountText = "8,88";
        dialog.AddCommand.Execute(null);
        dialog.SelectedMethod = dialog.Methods[1];
        dialog.AddCommand.Execute(null);
        Assert.True(dialog.HasTerms);
        Assert.Null(dialog.SelectedPlan!.Plan);
        dialog.SelectedPlan = dialog.Options[1];
        Assert.Contains("7,51", dialog.Review);
        dialog.FinishCommand.Execute(null);
        var plan = Assert.IsType<PaymentPlan>(draft.Plan);
        Assert.Equal(251, plan.Dues[0].Amount);
        Assert.Equal(751, plan.Dues[1].Amount);
        Assert.Equal(new DateOnly(2026, 12, 20), PaymentPlan.IssueDate(new DateTimeOffset(2026,12,21,2,59,0,TimeSpan.Zero)));
        Assert.Throws<InvalidOperationException>(() => draft.Body("sale", "s1", DateTimeOffset.Now.AddDays(2)));
        Assert.Throws<InvalidOperationException>(() => SaleStore.Save(db, draft, "s1", "03", nfce: true));
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM outbox"));
        var saved = SaleStore.Save(db, draft, "s1", "03");
        var body = Json.Parse(db.Scalar("SELECT body FROM outbox")!);
        Assert.Equal(saved.Id, body.Str("id"));
        Assert.Equal(term.Id, body["conditions"].Str("paymentTermId"));
        var payments = body.Array("payments")!;
        Assert.Equal("8.88", payments[0].Str("amount"));
        Assert.Null(payments[0]!["schedule"]);
        Assert.Equal(2, payments[1].Int("installments"));
        Assert.True(JsonNode.DeepEquals(plan.Schedule(), payments[1]!["schedule"]));
        var lines = Receipt.Lines(new ReceiptInfo("Loja", "", "Centro", "Operador", saved.Code, true, DateTimeOffset.Now), draft);
        Assert.Contains(lines, line => line.Contains("Vence") && line.Contains("7,51"));
        draft.RemovePayment(1);
        Assert.Null(draft.Plan);
    }

    [Fact]
    public void ASaleIsSavedQueuedAndTakesTheStock()
    {
        var draft = new SaleDraft();
        draft.Add(Coffee, 30000);
        var delivery = SaleStore.ProductByCode(db, "ENTREGA", "s1")!;
        Assert.False(delivery.ControlsStock);
        draft.Add(delivery);
        draft.AddPayment(Cash, draft.Totals().Total, 10000);
        var saved = SaleStore.Save(db, draft, "s1", "03");
        Assert.Equal("D03-000001", saved.Code);
        Assert.Equal(6670, saved.Total);
        Assert.Equal(3330, saved.Change);
        Assert.Equal("66.70", db.Scalar("SELECT total FROM sales_order WHERE id = $id", "id", saved.Id));
        Assert.Equal("1", db.Scalar("SELECT json_extract(json, '$.provisional') FROM sales_order"));
        Assert.Equal("5.0000", db.Scalar("SELECT available FROM stock_balance WHERE id = 'b1'"));
        Assert.Equal("7.0000", db.Scalar("SELECT quantity FROM stock_balance WHERE id = 'b1'"));
        Assert.Equal("50.0000", db.Scalar("SELECT available FROM stock_balance WHERE id = 'b2'"));
        Assert.Equal("pending", db.Scalar("SELECT status FROM outbox"));
        var body = Json.Parse(db.Scalar("SELECT body FROM outbox")!);
        Assert.Equal(saved.Code, body.Str("provisionalCode"));
        Assert.Equal(2, body.Array("items")!.Count);
        draft.Clear();
        draft.Add(Coffee);
        draft.AddPayment(Card, draft.Totals().Total, 0);
        Assert.Equal("D03-000002", SaleStore.Save(db, draft, "s1", "03").Code);
    }

    [Fact]
    public void ASaleMustBePaidInFull()
    {
        var draft = new SaleDraft();
        draft.Add(Coffee);
        draft.AddPayment(Cash, 100, 0);
        Assert.Throws<InvalidOperationException>(() => SaleStore.Save(db, draft, "s1", "03"));
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM sales_order"));
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM outbox"));
        Assert.Equal("8.0000", db.Scalar("SELECT available FROM stock_balance WHERE id = 'b1'"));
        Assert.Throws<InvalidOperationException>(() => SaleStore.Save(db, new SaleDraft(), "s1", "03"));
    }

    [Fact]
    public void TheSearchesFindByNameCodeAndDocument()
    {
        var products = SaleStore.FindProducts(db, "café", "", "s1");
        Assert.Single(products);
        Assert.Equal(80000, products[0].Available);
        Assert.Equal(3, SaleStore.FindProducts(db, "", "", "s1").Count);
        Assert.Single(SaleStore.FindProducts(db, "", "c2", "s1"));
        Assert.Single(SaleStore.FindProducts(db, "7891000100103", "", "s1"));
        Assert.Single(SaleStore.FindProducts(db, "cafe-", "", "s1"));
        // Without case nor accents, on both sides: the LIKE of SQLite only folds the ASCII letters
        Assert.Single(SaleStore.FindProducts(db, "CAFÉ", "", "s1"));
        Assert.Equal("acao joao", Fold.Text("AÇÃO João"));
        Assert.Equal("cafe-1", Fold.Text("cafe-1"));
        Assert.Empty(SaleStore.FindProducts(db, "100%", "", "s1"));
        Assert.Equal("c1", SaleStore.FindCustomers(db, "maria").Single().Id);
        Assert.Equal("c2", SaleStore.FindCustomers(db, "987.654").Single().Id);
        var methods = SaleStore.PosPaymentMethods(db);
        Assert.Equal(["Dinheiro", "Crédito"], methods.Select(m => m.Name));
        Assert.Equal(6, methods[1].MaxInstallments);
        Assert.Equal("k1", SaleStore.OpenCashSession(db, "s1", "u1"));
        Assert.Equal("", SaleStore.OpenCashSession(db, "s1", "u2"));
        Assert.Equal(["Frios", "Mercearia"], SaleStore.Categories(db).Select(c => c.Name));
    }

    [Fact]
    public void TheReceiptSaysWhatWasSold()
    {
        var draft = new SaleDraft { Customer = new CustomerInfo("c1", "Maria Souza", "") };
        draft.Add(Coffee, 20000);
        draft.SetLineDiscount(0, 1000);
        draft.AddPayment(Cash, draft.Totals().Total, 5000);
        var lines = Receipt.Lines(new ReceiptInfo("Mercado Bom Preço", "CNPJ 12.345.678/0001-99", "Loja Centro", "Ana", "D03-000001",
            true, new DateTimeOffset(2026, 11, 24, 10, 30, 0, TimeSpan.Zero)), draft);
        Assert.All(lines, l => Assert.True(l.Length <= Receipt.Width, l));
        Assert.Contains("Venda D03-000001 (provisório)", lines);
        Assert.Contains(Receipt.Spread("TOTAL", "R$ 34,02"), lines);
        Assert.Contains(Receipt.Spread("Troco", "R$ 15,98"), lines);
        Assert.Contains(lines, l => l.Contains("Não é documento fiscal"));
    }

    [Fact]
    public async Task TheQueueSendsTheSaleAndTheFinalCodeReplacesTheProvisional()
    {
        var draft = new SaleDraft();
        draft.Add(Coffee);
        draft.AddPayment(Cash, draft.Totals().Total, 0);
        var saved = SaleStore.Save(db, draft, "s1", "03");
        var fake = new FakeApi();
        fake.On("POST /sales-orders", (_, body) =>
        {
            var sent = Json.Parse(body);
            return (201, new JsonObject
            {
                ["id"] = sent.Str("id"), ["code"] = "PV-000042", ["status"] = "completed", ["storeId"] = "s1", ["total"] = "18.90",
                ["issueDate"] = "2026-11-24", ["stockReview"] = true,
            }.ToJsonString());
        });
        var tokens = new Tokens();
        tokens.Set("a", "r");
        using var api = new ApiClient("https://api.test/v1", tokens, fake);
        Assert.Equal(1, await new SyncEngine(db, api).PushAsync());
        Assert.Equal("PV-000042|1", db.Scalar("SELECT code || '|' || stock_review FROM sales_order WHERE id = $id", "id", saved.Id));
        Assert.Equal("sent", db.Scalar("SELECT status FROM outbox"));
    }

    [Fact]
    public async Task OpeningTheCashUsesTheAccountOfTheStore()
    {
        var fake = new FakeApi();
        fake.On("GET /financial-accounts", 200, """[{"id":"a0","storeId":null},{"id":"a1","storeId":"s1"}]""");
        fake.On("POST /cash-sessions/open", (_, body) =>
            (201, $$"""{"id":"k9","storeId":"s1","operatorId":"u2","status":"open","financialAccountId":"{{Json.Parse(body).Str("financialAccountId")}}"}"""));
        var tokens = new Tokens();
        tokens.Set("a", "r");
        using var api = new ApiClient("https://api.test/v1", tokens, fake);
        Assert.Equal("k9", await SaleStore.OpenCashAsync(db, api, "s1", 10000));
        Assert.Equal("k9", SaleStore.OpenCashSession(db, "s1", "u2"));
        Assert.Contains("\"openingAmount\":\"100.00\"", fake.Posts("/cash-sessions/open").Single().Body);
        Assert.Contains("\"financialAccountId\":\"a1\"", fake.Posts("/cash-sessions/open").Single().Body);
    }
}

public class ServiceOrderTests : IDisposable
{
    readonly TempDir dir = new();
    readonly LocalDb db;

    public ServiceOrderTests() => db = Fixtures.SaleDb(dir);

    public void Dispose()
    {
        db.Dispose();
        dir.Dispose();
    }

    static ServiceOrderDraft Draft() => new()
    {
        NewCustomer = new NewCustomer("João Pedro", "529.982.247-25", "11 98888-7777"),
        ReportedIssue = "Não liga depois de molhar.",
        Priority = "high",
        Equipments = [new Equipment("Celular", "Samsung", "A54", Imei: "356789012345678")],
    };

    [Fact]
    public void TheDraftIsChecked()
    {
        Assert.Equal("", ServiceOrderStore.Check(Draft()));
        Assert.Contains("cliente", ServiceOrderStore.Check(Draft() with { NewCustomer = new NewCustomer("", "", "") }));
        Assert.Contains("CPF", ServiceOrderStore.Check(Draft() with { NewCustomer = new NewCustomer("A", "123", "") }));
        Assert.Contains("defeito", ServiceOrderStore.Check(Draft() with { ReportedIssue = " " }));
        Assert.Contains("equipamento", ServiceOrderStore.Check(Draft() with { Equipments = [] }));
        Assert.Contains("tipo", ServiceOrderStore.Check(Draft() with { Equipments = [new Equipment("")] }));
        Assert.Contains("passou", ServiceOrderStore.Check(Draft() with { PromisedAt = DateTimeOffset.Now.AddDays(-1) }));
        Assert.Equal(18, ServiceOrderStore.ParsePromised("25/11/2030")!.Value.Hour);
        Assert.Equal(9, ServiceOrderStore.ParsePromised("25/11/2030 09:30")!.Value.Hour);
        Assert.Null(ServiceOrderStore.ParsePromised(""));
        Assert.Throws<FormatException>(() => ServiceOrderStore.ParsePromised("amanhã"));
    }

    [Fact]
    public void TheNewCustomerGoesFirstAndTheOrderIsFound()
    {
        var saved = ServiceOrderStore.Save(db, Draft(), "s1", "03");
        Assert.Equal("D03-OS000001", saved.Code);
        Assert.Equal(["partner", "service_order"], db.Rows("SELECT kind FROM outbox ORDER BY created_at, id", r => r.GetString(0)));
        var customer = Json.Parse(db.Scalar("SELECT body FROM outbox WHERE kind = 'partner'")!);
        Assert.Equal(("individual", "52998224725"), (customer.Str("personType"), customer.Str("document")));
        var body = Json.Parse(db.Scalar("SELECT body FROM outbox WHERE kind = 'service_order'")!);
        Assert.Equal(saved.CustomerId, body.Str("customerId"));
        Assert.Equal("Samsung", body.Array("equipments")![0].Str("brand"));
        Assert.Null(body.Array("equipments")![0]!["serialNumber"]);
        foreach (var text in new[] { "João", "OS000001", "a54", "356789", "" })
            Assert.Equal(saved.Id, ServiceOrderStore.Find(db, text, "active", "s1").Single().Id);
        Assert.Empty(ServiceOrderStore.Find(db, "", "delivered", "s1"));
        var row = ServiceOrderStore.Find(db, "", "", "s1").Single();
        Assert.True(row.Pending);
        Assert.Equal("Celular Samsung A54", row.Equipment);
        var detail = ServiceOrderStore.DetailLines(ServiceOrderStore.Detail(db, saved.Id)!);
        Assert.Contains("OS D03-OS000001 (provisório, ainda na fila de envio)", detail);
        Assert.Contains("Prioridade: Alta", detail);
        Assert.Contains("Cliente: João Pedro", detail);
    }

    [Fact]
    public void TheIntakeReceiptHasTheSignatureLine()
    {
        var lines = ServiceOrderStore.IntakeLines("Assistência Técnica Exemplo de Nome Bem Comprido Ltda", "Centro", "D03-OS000001", true,
            DateTimeOffset.Now, Draft());
        Assert.All(lines, l => Assert.True(l.Length <= Receipt.Width, l));
        Assert.Contains("OS D03-OS000001 (provisório)", lines);
        Assert.Equal("Assinatura do cliente", lines[^1]);
        Assert.Contains("   IMEI: 356789012345678", lines);
    }

    [Fact]
    public void TheStockOfAProductByWarehouse()
    {
        var rows = ServiceOrderStore.StockOf(db, "p1");
        Assert.Equal(2, rows.Count);
        Assert.Equal(new StockRow("Loja", "10", "2", "8"), rows[0]);
    }
}
