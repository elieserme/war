using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.ServiceOrders;
using Decisao.Desktop.Core.Stock;
using Decisao.Desktop.Core.Sync;
using Decisao.Desktop.ViewModels;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Tests;

/// <summary>Rastreamento por lote ou número de série (docs/04 §6.3) on the desktop.</summary>
public class TrackingTests : IDisposable
{
    readonly TempDir dir = new();
    readonly LocalDb db;

    public TrackingTests()
    {
        db = Fixtures.SaleDb(dir);
        Tracked(db);
    }

    public void Dispose()
    {
        db.Dispose();
        dir.Dispose();
    }

    /// <summary>A phone sold by its serial number and a milk sold by its lot.</summary>
    internal static void Tracked(LocalDb db)
    {
        var writer = new MirrorWriter(db);
        writer.Upsert("product", Json.Parse("""{"id":"p5","kind":"product","sku":"CEL","barcode":"789000000005","name":"Celular X","salePrice":"1000.00","controlsStock":true,"allowFraction":false,"active":true,"tracking":"serial"}"""));
        writer.Upsert("stock_balance", Json.Parse("""{"id":"b5","productId":"p5","warehouseId":"w1","storeId":"s1","quantity":"5.0000","available":"5.0000"}"""));
        writer.Upsert("stock_balance", Json.Parse("""{"id":"b6","productId":"p6","warehouseId":"w1","storeId":"s1","quantity":"5.0000","available":"5.0000"}"""));
        writer.Upsert("product", Json.Parse("""{"id":"p6","kind":"product","sku":"LEITE","barcode":"789000000006","name":"Leite 1 L","salePrice":"5.00","controlsStock":true,"allowFraction":false,"active":true,"tracking":"lot"}"""));
    }

    [Fact]
    public void TheRulesOfTheLots()
    {
        Assert.Equal("serial", Lots.TrackingOf(Json.Parse("""{"tracking":"serial"}""")));
        Assert.Equal("none", Lots.TrackingOf(Json.Parse("""{}""")));
        IReadOnlyList<LotEntry> lots = [];
        lots = Lots.Add(lots, "L1", Lots.Lot, 20000);
        lots = Lots.Add(lots, "l1", Lots.Lot);
        lots = Lots.Add(lots, "L2", Lots.Lot);
        Assert.Equal("L1 (3), L2 (1)", Lots.Summary(lots, Lots.Lot));
        Assert.Null(Lots.Problem(Lots.Lot, 40000, lots));
        Assert.Equal("os lotes somam 4 de 5", Lots.Problem(Lots.Lot, 50000, lots));
        Assert.Equal("falta o lote", Lots.Problem(Lots.Lot, 10000, []));
        Assert.Null(Lots.Problem(Lots.None, 10000, []));
        // A serial number goes in once
        IReadOnlyList<LotEntry> serials = Lots.Add(Lots.Add([], "SN1", Lots.Serial), "sn1", Lots.Serial);
        Assert.Single(serials);
        Assert.Equal("""[{"code":"SN1","quantity":"1.0000"}]""", Lots.Body(serials, Lots.Serial).ToJsonString());
        Assert.Equal("um código aparece duas vezes", Lots.Problem(Lots.Serial, 20000, [new("A", 10000), new("a", 10000)]));
        // The expiration
        var today = new DateTime(2026, 12, 15);
        Assert.Equal("vencido", Lots.ExpirationState("2026-12-14", today));
        Assert.Equal("vence em breve", Lots.ExpirationState("2027-01-14", today));
        Assert.Equal("", Lots.ExpirationState("2027-02-01", today));
        Assert.Equal("14/12/2026 (vencido)", Lots.Expiration("2026-12-14", today));
        Assert.Equal("", Lots.Expiration("", today));
    }

    [Fact]
    public void TheLotOfTheApiSaysWhereItIs()
    {
        var lot = LotInfo.From(Json.Parse("""
            {"id":"l1","productId":"p6","name":"Leite","sku":"LEITE","kind":"lot","code":"L1","expirationDate":"2027-01-10",
             "quantity":"7.0000","balances":[
               {"warehouseId":"w2","warehouseCode":"02","warehouseName":"Outra","storeId":"s2","storeName":"Norte","quantity":"4.0000"},
               {"warehouseId":"w1","warehouseCode":"01","warehouseName":"Loja","storeId":"s1","storeName":"Centro","quantity":"3.0000"}]}
            """));
        Assert.Equal(30000, lot.QuantityIn("s1"));
        Assert.Equal(70000, lot.QuantityIn(""));
        Assert.Equal("Centro · 01 (3) · Norte · 02 (4)", lot.Where("s1"));
    }

    [Fact]
    public void TheSaleCarriesTheLotsAndPrintsThem()
    {
        var phone = SaleStore.ProductByCode(db, "CEL", "s1")!;
        Assert.Equal("serial", phone.Tracking);
        var draft = new SaleDraft();
        var i = draft.AddWithLot(phone, "SN-1");
        draft.AddWithLot(phone, "SN-2");
        Assert.Equal(i, draft.AddWithLot(phone, "sn-1"));
        Assert.Equal(20000, draft[0].Quantity);
        Assert.Null(draft[0].LotsProblem);
        var milk = SaleStore.ProductByCode(db, "LEITE", "s1")!;
        draft.Add(milk);
        Assert.Equal(["Leite 1 L: falta o lote"], draft.LotProblems());
        draft.SetLots(1, [new LotEntry("L9", 10000)]);
        Assert.Empty(draft.LotProblems());
        var coffee = SaleStore.ProductByCode(db, "CAFE-1", "s1")!;
        draft.Add(coffee);
        var items = draft.Body("v1", "s1", DateTimeOffset.Now)["items"]!.AsArray();
        Assert.Equal("""[{"code":"SN-1","quantity":"1.0000"},{"code":"SN-2","quantity":"1.0000"}]""", items[0]!["lots"]!.ToJsonString());
        Assert.Equal("""[{"code":"L9","quantity":"1.0000"}]""", items[1]!["lots"]!.ToJsonString());
        Assert.Null(items[2]!["lots"]);
        draft.AddPayment(new PaymentMethod("m1", "Dinheiro", "cash", true, 1), draft.Totals().Total, 0);
        var lines = Receipt.Lines(new ReceiptInfo("Empresa", "", "Loja", "Ana", "D07-000001", true, DateTimeOffset.Now), draft);
        Assert.Contains("  Série: SN-1, SN-2", lines);
        Assert.Contains("  Lote: L9 (1)", lines);
    }

    [Fact]
    public void TheServiceOrderShowsTheLotsOfItsParts()
    {
        var order = Json.Parse("""
            {"code":"OS-000001","status":"in_progress","items":[{"description":"Tela","quantity":"1.0000","unitPrice":"200.00","total":"200.00",
             "lots":[{"code":"SN-77","quantity":"1.0000"}]}],"total":"200.00"}
            """);
        Assert.Contains("    Lotes: SN-77 (1)", ServiceOrderStore.DetailLines(order));
    }
}

public class PosTrackingTests
{
    static async Task<SignedIn> StartAsync()
    {
        var s = await SignedIn.StartAsync();
        using var db = s.Session.OpenDb();
        TrackingTests.Tracked(db);
        return s;
    }

    static JsonObject Pay(SignedIn s, PosViewModel pos)
    {
        using var db = s.Session.OpenDb();
        Assert.Single(new SyncEngine(db, s.Session.Api).Items());
        return Json.Parse(db.Scalar("SELECT body FROM outbox")!);
    }

    static bool PayInCash(DialogViewModel d)
    {
        if (d is not PaymentViewModel pay)
            return true;
        // The remaining in cash, then finish
        pay.EnterCommand.Execute(null);
        pay.EnterCommand.Execute(null);
        return pay.Result == true;
    }

    [Fact]
    public async Task ATrackedProductAsksItsSerialNumbersAndTheyGoUp()
    {
        using var s = await StartAsync();
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        // Added, the picker opens: the reader reads the serial number and gives Enter
        s.Dialogs.Answer = d =>
        {
            if (d is LotPickerViewModel picker)
            {
                Assert.True(picker.Serial);
                picker.Code = "SN-100";
                picker.AddCodeCommand.Execute(null);
                return true;
            }
            return PayInCash(d);
        };
        pos.Search = "789000000005";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        Assert.Equal("Séries: SN-100", pos.Cart[0].Lots);
        Assert.False(pos.Cart[0].LotsWrong);

        await pos.PayCommand.ExecuteAsync(null);
        Assert.Empty(pos.Cart);
        var body = Pay(s, pos);
        Assert.Equal("""[{"code":"SN-100","quantity":"1.0000"}]""", body["items"]![0]!["lots"]!.ToJsonString());
        Assert.Contains("  Série: SN-100", Assert.Single(s.Printer.Printed));
    }

    [Fact]
    public async Task WithoutTheLotsTheSaleAsksAndWrongLotsDoNotGo()
    {
        using var s = await StartAsync();
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        // The picker given up: the line has no lot
        s.Dialogs.Answer = d => d is not LotPickerViewModel;
        pos.Search = "LEITE";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        Assert.Equal("Lotes: falta o lote (F7)", pos.Cart[0].Lots);
        Assert.True(pos.Cart[0].LotsWrong);

        // "Informar": nothing is saved
        s.Dialogs.Answer = d => d is not MessageViewModel { Question: true };
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Single(pos.Cart);
        Assert.Contains(s.Dialogs.Shown.OfType<MessageViewModel>(), m => m.Text.StartsWith("Sem lote ou número de série: Leite 1 L"));

        // A lot that does not add up stops the sale
        s.Dialogs.Answer = d =>
        {
            if (d is LotPickerViewModel picker)
            {
                picker.Code = "L1";
                picker.LotQuantity = "3";
                picker.AddCodeCommand.Execute(null);
                return true;
            }
            return true;
        };
        await pos.LotsOfLineCommand.ExecuteAsync(null);
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Contains(s.Dialogs.Shown.OfType<MessageViewModel>(), m => m.Text.StartsWith("Confira os lotes (F7): Leite 1 L: os lotes somam 3 de 1"));
        Assert.Single(pos.Cart);

        // "Vender sem": the sale goes without the lots
        s.Dialogs.Answer = d => d is LotPickerViewModel picker ? Remove(picker) : PayInCash(d);
        await pos.LotsOfLineCommand.ExecuteAsync(null);
        await pos.PayCommand.ExecuteAsync(null);
        Assert.Empty(pos.Cart);
        Assert.Null(Pay(s, pos)["items"]![0]!["lots"]);
    }

    static bool Remove(LotPickerViewModel picker)
    {
        picker.SelectedEntry = picker.Entries.First();
        picker.RemoveEntryCommand.Execute(null);
        return true;
    }

    [Fact]
    public async Task ASerialNumberReadAddsItsProduct()
    {
        using var s = await StartAsync();
        s.Fake.On("GET /stock/lots", 200, """
            [{"id":"l1","productId":"p5","name":"Celular X","sku":"CEL","kind":"serial","code":"SN-555","quantity":"1.0000",
              "balances":[{"warehouseId":"w1","warehouseCode":"01","warehouseName":"Loja","storeId":"s1","storeName":"Centro","quantity":"1.0000"}]}]
            """);
        var pos = new PosViewModel(s.Services, () => { });
        pos.Refresh();
        pos.Search = "SN-555";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        Assert.Equal("", pos.Search);
        Assert.Equal("Celular X", pos.Cart[0].Name);
        Assert.Equal("Séries: SN-555", pos.Cart[0].Lots);
        Assert.Contains(s.Fake.Requests, r => r.Path == "/stock/lots");
    }

    [Fact]
    public async Task ThePageOfTheLotsShowsWhereItIsAndItsPath()
    {
        using var s = await StartAsync();
        const string lot = """
            {"id":"l1","productId":"p6","name":"Leite 1 L","sku":"LEITE","kind":"lot","code":"L1","expirationDate":"2027-01-10","quantity":"3.0000",
             "location":"Corredor 2","balances":[{"warehouseId":"w1","warehouseCode":"01","warehouseName":"Loja","storeId":"s1","storeName":"Centro","quantity":"3.0000"}]}
            """;
        s.Fake.On("GET /stock/lots", 200, $"[{lot}]");
        s.Fake.On("GET /stock/lots/l1/trace", 200, $$"""
            {"lot":{{lot}},"events":[
              {"movementId":"m1","occurredAt":"2026-12-01T10:00:00Z","direction":"in","reason":"purchase","quantity":"5.0000",
               "documentCode":"REC-000001","sourceType":"purchase_receipt","partnerName":"Laticínios Sul","partnerRole":"supplier",
               "storeName":"Centro","warehouseCode":"01"},
              {"movementId":"m2","occurredAt":"2026-12-02T10:00:00Z","direction":"out","reason":"sale","quantity":"2.0000",
               "documentCode":"PV-000009","sourceType":"sales_order","partnerName":"Maria Souza","partnerRole":"customer",
               "storeName":"Centro","warehouseCode":"01"}]}
            """);
        var page = new LotsViewModel(s.Services);
        page.Show("L1");
        await WaitFor(() => page.Events.Count == 2);
        Assert.Equal("L1", Assert.Single(page.Rows).Code);
        Assert.Equal("Centro · 01 (3)", page.Rows[0].Where);
        Assert.Equal("Lote L1", page.Header);
        Assert.Contains("Localização: Corredor 2", page.Facts);
        Assert.Equal("Compra · REC-000001", page.Events[0].What);
        Assert.Equal("Fornecedor: Laticínios Sul", page.Events[0].Partner);
        Assert.Equal("−2", page.Events[1].Quantity);
        Assert.Equal("Cliente: Maria Souza", page.Events[1].Partner);
    }

    static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }
}
