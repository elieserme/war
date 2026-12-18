using System.Text;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Tests;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

/// <summary>The answers of the fake API for the NFC-e (docs/11 §14): the sale, the document and the print.</summary>
static class NfceApi
{
    public const string Key = "35261212345678000199650010000000071000000071";

    public static JsonObject Document(string saleId, string status, JsonArray? messages = null) => new()
    {
        ["id"] = "doc-" + saleId[..8], ["kind"] = "nfce", ["environment"] = "homologacao", ["sourceType"] = "sales_order",
        ["sourceId"] = saleId, ["status"] = status, ["series"] = "1", ["number"] = status == "authorized" ? "7" : null,
        ["accessKey"] = status == "authorized" ? Key : null,
        ["qrCode"] = status == "authorized" ? "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=" + Key + "|3|2" : null,
        ["consultUrl"] = status == "authorized" ? "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta" : null,
        ["authorizedAt"] = status == "authorized" ? "2026-12-15T13:00:00Z" : null, ["messages"] = messages ?? [],
        ["createdAt"] = SyncEngine.UtcStamp(-2),
    };

    public static JsonObject Print(string saleId, bool nfce) => new()
    {
        ["company"] = new JsonObject { ["name"] = "Mercado Bom Ltda", ["document"] = "12.345.678/0001-99", ["address"] = "Rua A, 1 - Centro, São Paulo/SP" },
        ["store"] = new JsonObject { ["name"] = "Loja Centro", ["address"] = null },
        ["customer"] = null,
        ["order"] = new JsonObject
        {
            ["id"] = saleId, ["code"] = "V-000042", ["completedAt"] = "2026-12-15T12:59:00Z", ["subtotal"] = "37.80", ["discountAmount"] = "0.00",
            ["freightAmount"] = "0.00", ["otherAmount"] = "0.00", ["total"] = "37.80", ["changeAmount"] = "12.20",
            ["items"] = new JsonArray(new JsonObject
            {
                ["description"] = "Café 500 g", ["quantity"] = "2.0000", ["unitCode"] = "UN", ["unitPrice"] = "18.90", ["total"] = "37.80",
                ["discountAmount"] = "0.00",
            }),
        },
        ["payments"] = new JsonArray(new JsonObject { ["method"] = "Dinheiro", ["amount"] = "37.80", ["installments"] = 1, ["receivedAmount"] = "50.00" }),
        ["nfce"] = nfce
            ? new JsonObject
            {
                ["series"] = "1", ["number"] = "7", ["accessKey"] = Key, ["qrCode"] = "https://qr.test/?p=" + Key,
                ["consultUrl"] = "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", ["environment"] = "homologacao",
                ["authorizedAt"] = "2026-12-15T13:00:00Z",
            }
            : null,
    };

    /// <summary>The sale goes up (its record back), the NFC-e is answered pending and authorized at the first refresh.</summary>
    public static void Routes(FakeApi api, Func<string, JsonObject>? issue = null)
    {
        api.On("POST /sales-orders", (_, body) =>
        {
            var sale = Json.Parse(body);
            return (201, new JsonObject
            {
                ["id"] = sale.Str("id"), ["code"] = "V-000042", ["status"] = "completed", ["storeId"] = sale.Str("storeId"),
                ["issueDate"] = "2026-12-15", ["total"] = "37.80",
            }.ToJsonString());
        });
        api.On("POST /sales-orders/*/nfce", (request, _) =>
        {
            var sale = request.RequestUri!.AbsolutePath.Split('/')[^2];
            return (202, (issue?.Invoke(sale) ?? Document(sale, "pending")).ToJsonString());
        });
        api.On("POST /fiscal-documents/*/refresh", (request, _) =>
        {
            var sale = api.Posts("/sales-orders").Select(p => Json.Parse(p.Body).Str("id")).Last();
            return (200, Document(sale, "authorized").ToJsonString());
        });
        api.On("GET /sales-orders/*/print", (request, _) => (200, Print(request.RequestUri!.AbsolutePath.Split('/')[^2], true).ToJsonString()));
    }
}

public class NfceSyncTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeApi fake = new();
    readonly LocalDb db;
    readonly ApiClient api;
    readonly SyncEngine engine;
    readonly string sale = UuidV7.New();

    public NfceSyncTests()
    {
        db = LocalDb.Open(dir.File("nfce.db"));
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        api = new ApiClient("https://api.test/v1", tokens, fake);
        engine = new SyncEngine(db, api);
        db.InTransaction(() =>
        {
            db.Execute("INSERT INTO sales_order (id, code, status, json) VALUES ($id, 'D01-000001', 'completed', '{}')", "id", sale);
            SyncEngine.Enqueue(db, "sales_order", sale, new JsonObject { ["id"] = sale, ["storeId"] = "s1" });
            Nfce.Enqueue(db, sale);
        });
    }

    public void Dispose()
    {
        db.Dispose();
        api.Dispose();
        dir.Dispose();
    }

    [Fact]
    public async Task TheNfceGoesAfterTheSaleAndIsFollowedUntilAuthorized()
    {
        NfceApi.Routes(fake);
        Assert.Equal(2, await engine.PushAsync());
        var paths = fake.Requests.Where(r => r.Method == "POST").Select(r => r.Path).ToList();
        Assert.Equal(["/sales-orders", $"/sales-orders/{sale}/nfce"], paths);
        var doc = Nfce.OfSale(db, sale)!;
        Assert.True(doc.Waiting);
        Assert.Equal("V-000042", doc.SaleCode);
        Assert.Null(Nfce.Queued(db, sale));

        Assert.Equal(1, await engine.FollowAsync());
        doc = Nfce.OfSale(db, sale)!;
        Assert.True(doc.Authorized);
        Assert.Equal("7", doc.Number);
        Assert.StartsWith("https://", doc.QrCode);
        // Final: no more refreshes
        Assert.Equal(0, await engine.FollowAsync());
        Assert.Single(fake.Requests, r => r.Path.EndsWith("/refresh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheNfceOfARefusedSaleWaitsAndGoesWithItsDiscard()
    {
        fake.On("POST /sales-orders", 422, FakeApi.ProblemBody("validation_failed", "O cliente está inativo."));
        Assert.Equal(0, await engine.PushAsync());
        Assert.DoesNotContain(fake.Requests, r => r.Path.EndsWith("/nfce", StringComparison.Ordinal));
        Assert.Equal(("pending", ""), Nfce.Queued(db, sale)!.Value);
        Assert.Single(Nfce.InQueue(db));

        var conflict = engine.Items().Single(i => i.Status == "conflict");
        engine.Discard(conflict.Id);
        Assert.Empty(engine.Items());
        Assert.Empty(Nfce.InQueue(db));
    }

    [Fact]
    public async Task AnNfceIssuedAlreadyIsFoundAtTheApi()
    {
        NfceApi.Routes(fake);
        fake.On("POST /sales-orders/*/nfce", 409, FakeApi.ProblemBody("fiscal_document_exists", "A venda já tem uma NFC-e."));
        fake.On("GET /fiscal-documents", new JsonArray(NfceApi.Document(sale, "authorized")));
        Assert.Equal(2, await engine.PushAsync());
        Assert.True(Nfce.OfSale(db, sale)!.Authorized);
        Assert.Contains(fake.Requests, r => r.Method == "GET" && r.Path == "/fiscal-documents");
        Assert.Equal(0, engine.Pending());
    }

    [Fact]
    public async Task ARefusalOfTheNfceIsAConflictWithItsReason()
    {
        NfceApi.Routes(fake);
        fake.On("POST /sales-orders/*/nfce", 422, FakeApi.ProblemBody("fiscal_not_ready", "Falta configurar a NFC-e."));
        await engine.PushAsync();
        var (status, error) = Nfce.Queued(db, sale)!.Value;
        Assert.Equal("conflict", status);
        Assert.Contains("Falta configurar a NFC-e", error);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Nfce.WaitAsync(() => LocalDb.Open(db.File), api, sale, () => { }, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task ARejectedNfceKeepsTheReasonOfTheSefaz()
    {
        NfceApi.Routes(fake, s => NfceApi.Document(s, "rejected",
            new JsonArray(new JsonObject { ["code"] = "778", ["description"] = "NCM inexistente", ["correction"] = null })));
        await engine.PushAsync();
        var doc = Nfce.OfSale(db, sale)!;
        Assert.True(doc.Failed);
        Assert.Equal("778: NCM inexistente", doc.Message);
        Assert.Equal("Rejeitada", doc.StatusText);
    }
}

public class NfceReceiptTests
{
    [Fact]
    public void TheDanfeNfceHasTheKeyTheConsumerAndTheQrCode()
    {
        var lines = Receipt.OfPrint(NfceApi.Print("s1", true), "Ana Lima");
        Assert.All(lines.Where(l => Receipt.QrOf(l) is null), l => Assert.True(l.Length <= Receipt.Width, l));
        var text = string.Join('\n', lines);
        Assert.Contains("DANFE NFC-e", text);
        Assert.Contains("Venda V-000042", text);
        Assert.Contains("001 Café 500 g", text);
        Assert.Contains("VALOR A PAGAR", text);
        Assert.Contains("Troco", text);
        Assert.Contains("EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO", text);
        Assert.Contains("3526 1212 3456 7800 0199", text);
        Assert.Contains("CONSUMIDOR NÃO IDENTIFICADO", text);
        Assert.Contains("NFC-e nº 7 Série 1", text);
        Assert.DoesNotContain("Não é documento fiscal", text);
        Assert.Equal("https://qr.test/?p=" + NfceApi.Key, Receipt.QrOf(lines[^1]));
    }

    [Fact]
    public void WithoutTheNfceTheReceiptIsNotFiscal()
    {
        var lines = Receipt.OfPrint(NfceApi.Print("s1", false), "Ana Lima");
        Assert.Contains(lines, l => l.Contains("Não é documento fiscal"));
        Assert.DoesNotContain(lines, l => Receipt.QrOf(l) is not null);
        Assert.Contains(lines, l => l.StartsWith("TOTAL", StringComparison.Ordinal));
    }

    [Fact]
    public void TheQrCodeHasItsQuietZone()
    {
        var modules = QrMatrix.Of("https://qr.test/?p=" + NfceApi.Key);
        var size = modules.GetLength(0);
        Assert.Equal(size, modules.GetLength(1));
        Assert.True(size >= 29);
        Assert.False(modules[0, 0]);
        // The finder pattern starts after the 4 modules of the quiet zone
        Assert.True(modules[4, 4]);
    }

    [Fact]
    public void ThePostScriptOfCupsDrawsTheQrCodeAndTheAccents()
    {
        var ps = Encoding.Latin1.GetString(PostScriptReceipt.Of(Receipt.OfPrint(NfceApi.Print("s1", true), "Ana Lima")));
        Assert.StartsWith("%!PS-Adobe-3.0", ps);
        Assert.Contains("rectfill", ps);
        Assert.Contains("ISOLatin1Encoding", ps);
        // "Café" in Latin-1: the é is \351
        Assert.Contains("(001 Caf\\351 500 g) show", ps);
        Assert.EndsWith("%%EOF\n", ps);
    }
}

public class NfcePosTests
{
    static void PayInCash(SignedIn s) => s.Dialogs.Answer = d =>
    {
        if (d is PaymentViewModel pay)
        {
            pay.AmountText = "50,00";
            pay.EnterCommand.Execute(null);
            pay.EnterCommand.Execute(null);
            return pay.Result == true;
        }
        return true;
    };

    static async Task Sell(PosViewModel pos)
    {
        pos.Refresh();
        pos.Search = "7891000100103";
        await pos.AddByCodeCommand.ExecuteAsync(null);
        await pos.PayCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task TheSaleWithTheNfcePrintsTheDanfeWithTheQrCode()
    {
        using var s = await SignedIn.StartAsync("fiscal.issue");
        s.Session.Settings.IssueNfce = true;
        NfceApi.Routes(s.Fake);
        PayInCash(s);
        var pos = new PosViewModel(s.Services, () =>
        {
            using var db = s.Session.OpenDb();
            new SyncEngine(db, s.Session.Api).PushAsync().GetAwaiter().GetResult();
        })
        { NfceEvery = TimeSpan.FromMilliseconds(20) };
        await Sell(pos);

        var printed = Assert.Single(s.Printer.Printed);
        Assert.Contains("DANFE NFC-e", printed);
        Assert.Contains(Receipt.QrMarker + "https://qr.test/", printed);
        Assert.Equal("NFC-e nº 7 da venda D07-000001 autorizada.", pos.NfceText);
        Assert.False(pos.NfceWarning);

        // The page of the notes shows it and prints it again
        var notes = new NfceViewModel(s.Services, () => { });
        notes.Refresh();
        notes.Selected = Assert.Single(notes.Rows);
        Assert.Equal("Autorizada (homologação)", notes.Selected.Status);
        Assert.True(notes.PrintCommand.CanExecute(null));
        Assert.False(notes.IssueAgainCommand.CanExecute(null));
        await notes.PrintCommand.ExecuteAsync(null);
        Assert.Equal(2, s.Printer.Printed.Count);
    }

    [Fact]
    public async Task OfflineTheReceiptSaysTheNfceGoesLater()
    {
        using var s = await SignedIn.StartAsync("fiscal.issue");
        s.Session.Settings.IssueNfce = true;
        s.Fake.Offline = true;
        PayInCash(s);
        var pos = new PosViewModel(s.Services, () => { })
        {
            NfceTimeout = TimeSpan.FromMilliseconds(200), NfceEvery = TimeSpan.FromMilliseconds(20),
        };
        await Sell(pos);

        var printed = Assert.Single(s.Printer.Printed);
        Assert.Contains("Não é documento fiscal", printed);
        Assert.Contains("NFC-e: emitida quando a venda chegar", printed);
        Assert.True(pos.NfceWarning);
        using var db = s.Session.OpenDb();
        Assert.Equal(("pending", ""), Nfce.Queued(db, Assert.Single(Nfce.InQueue(db)).SaleId)!.Value);
    }

    [Fact]
    public async Task OfflineWithTheCertificateTheDanfeSaysContingency()
    {
        using var s = await SignedIn.StartAsync("fiscal.issue");
        s.Session.Settings.IssueNfce = true;
        PayInCash(s);
        // The certificate kept and the PDV registered while online
        s.Fake.On("PUT /fiscal/nfce-stations/*", new JsonObject
        {
            ["id"] = "st-1", ["name"] = "PC", ["series"] = 2, ["environment"] = "homologacao", ["nextNumber"] = 4,
            ["cnpj"] = "12345678000199", ["ufCode"] = 35, ["qrCodeUrl"] = "https://qr.test/qrcode", ["consultUrl"] = "https://consulta.test",
            ["available"] = true, ["reason"] = null,
        });
        using (var db = s.Session.OpenDb())
        {
            NfceContingency.Keep(db, s.Session.Sealer, ContingencyTests.Pfx("12345678000199", "s"), "s", s.Session.CompanyCnpj,
                DateTimeOffset.Now);
            await NfceContingency.RefreshAsync(db, s.Session.Api, "PC");
        }
        s.Fake.Offline = true;
        s.Session.Reached(false);
        var pos = new PosViewModel(s.Services, () => { });
        await Sell(pos);

        var printed = Assert.Single(s.Printer.Printed);
        Assert.Contains("DANFE NFC-e", printed);
        Assert.Contains("EMITIDA EM CONTINGÊNCIA", printed);
        Assert.Contains("Pendente de autorização", printed);
        Assert.Contains("NFC-e nº 4 Série 2", printed);
        Assert.Contains(Receipt.QrMarker + "https://qr.test/qrcode?p=35", printed);
        Assert.DoesNotContain("Não é documento fiscal", printed);
        Assert.Equal("NFC-e nº 4 da venda D07-000001 emitida em contingência: vai para a SEFAZ quando a conexão voltar.", pos.NfceText);

        // Notas NFC-e: one line, printed again as it was
        var notes = new NfceViewModel(s.Services, () => { });
        notes.Refresh();
        notes.Selected = Assert.Single(notes.Rows);
        Assert.Equal("Em contingência (homologação)", notes.Selected.Status);
        Assert.True(notes.PrintCommand.CanExecute(null));
        await notes.PrintCommand.ExecuteAsync(null);
        Assert.Equal(printed, s.Printer.Printed[1]);
    }

    [Fact]
    public async Task OfflineWithoutTheCertificateTheNfceWaits()
    {
        using var s = await SignedIn.StartAsync("fiscal.issue");
        s.Session.Settings.IssueNfce = true;
        s.Fake.Offline = true;
        s.Session.Reached(false);
        PayInCash(s);
        var pos = new PosViewModel(s.Services, () => { })
        {
            NfceTimeout = TimeSpan.FromMilliseconds(200), NfceEvery = TimeSpan.FromMilliseconds(20),
        };
        await Sell(pos);
        Assert.Contains("Não é documento fiscal", Assert.Single(s.Printer.Printed));
        Assert.Contains("Sem contingência: Guarde o certificado A1", pos.NfceText);
    }

    [Fact]
    public async Task WithoutThePermissionTheSaleGoesWithoutTheNfce()
    {
        using var s = await SignedIn.StartAsync();
        s.Session.Settings.IssueNfce = true;
        PayInCash(s);
        await Sell(new PosViewModel(s.Services, () => { }));
        using var db = s.Session.OpenDb();
        Assert.Empty(Nfce.InQueue(db));
        Assert.Equal("", new PosViewModel(s.Services, () => { }).NfceText);
    }

    [Fact]
    public async Task ARejectedNfceIsToldAndCanBeIssuedAgain()
    {
        using var s = await SignedIn.StartAsync("fiscal.issue");
        s.Session.Settings.IssueNfce = true;
        NfceApi.Routes(s.Fake, sale => NfceApi.Document(sale, "rejected",
            new JsonArray(new JsonObject { ["code"] = "778", ["description"] = "NCM inexistente" })));
        PayInCash(s);
        var pos = new PosViewModel(s.Services, () =>
        {
            using var db = s.Session.OpenDb();
            new SyncEngine(db, s.Session.Api).PushAsync().GetAwaiter().GetResult();
        })
        { NfceEvery = TimeSpan.FromMilliseconds(20) };
        await Sell(pos);

        Assert.Contains("Não é documento fiscal", Assert.Single(s.Printer.Printed));
        Assert.Contains(s.Dialogs.Shown.OfType<MessageViewModel>(), m => m.Text.Contains("778: NCM inexistente"));
        Assert.True(pos.NfceWarning);

        var woken = 0;
        var notes = new NfceViewModel(s.Services, () => woken++);
        notes.Refresh();
        notes.Selected = Assert.Single(notes.Rows);
        Assert.True(notes.Selected.Warning);
        await notes.IssueAgainCommand.ExecuteAsync(null);
        Assert.Equal(1, woken);
        Assert.Equal("Na fila", notes.Rows[0].Status);
    }
}
