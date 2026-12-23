using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;
using Decisao.Nfce;
using Microsoft.Data.Sqlite;

namespace Decisao.Desktop.Tests;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

public class SignedNfceTests
{
    const string Cnpj = "11222333000181";
    static readonly JsonSerializerOptions Wire = JsonSerializerOptions.Web;
    static JsonObject Body(object value) => JsonSerializer.SerializeToNode(value, Wire)!.AsObject();

    static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=Local test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(tag))
        {
            writer.WriteObjectIdentifier("2.16.76.1.3.3");
            using (writer.PushSequence(tag)) writer.WriteCharacterString(UniversalTagNumber.UTF8String, Cnpj);
        }
        req.CertificateExtensions.Add(new X509Extension("2.5.29.17", writer.Encode(), false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(5));
    }

    [Fact]
    public void RestoredRegisterKeepsPendingXmlAndAcknowledgedNumbers()
    {
        using var dir = new TempDir();
        using var cert = Certificate();
        var profile = new OfflineProfile(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            17, 4, Cnpj, "Demo", "mei", "110042490114", "3550308", 1, cert.GetCertHashString(HashAlgorithmName.SHA256));
        var path = dir.File("restored.db");
        var now = DateTimeOffset.UtcNow;
        var sale = new CashSale(Guid.CreateVersion7(), now, null, 10,
            [new RetailItem("Cafe", "CAFE", "UN", null, "19059090", null, 0, "5102", "102", "07", "07", 10, 1, 0)]);
        OfflineNote Issue(OfflineRegister register, Guid id) => register.Issue(sale with { SaleId = id },
            new("Rua Teste", "1", "Centro", "Sao Paulo", profile.Municipality, "01001000"),
            new(now, "Conexao indisponivel"), cert);

        var first = Issue(new OfflineRegister(path, profile), sale.SaleId);
        Assert.Equal(5, first.Number);
        var restored = new OfflineRegister(path, profile with { LastNumber = 2 });
        var second = Issue(restored, Guid.CreateVersion7());
        Assert.Equal(6, second.Number);
        Assert.True(restored.Acknowledge(second.SaleId, second.Digest));
        Assert.Equal(first.SignedXml, Assert.Single(restored.Pending()).SignedXml);
        Assert.Equal(7, Issue(restored, Guid.CreateVersion7()).Number);
        var refreshed = new OfflineRegister(path, profile with { LastNumber = 10 });
        Assert.Equal(first.SignedXml, Issue(refreshed, sale.SaleId).SignedXml);
        Assert.Equal(11, Issue(refreshed, Guid.CreateVersion7()).Number);
        Assert.True(refreshed.Acknowledge(first.SaleId, first.Digest));
        Assert.Equal(new[] { 7, 11 }, refreshed.Pending().Select(x => x.Number));
    }

    [Fact]
    public void RegisterAcceptsDirectoryAliasButRejectsAnotherDatabase()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var cert = Certificate();
            var profile = new OfflineProfile(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
                17, 0, Cnpj, "Demo", "mei", "110042490114", "3550308", 1, cert.GetCertHashString(HashAlgorithmName.SHA256));
            var folder = root.CreateSubdirectory("real").FullName;
            var alias = OperatingSystem.IsWindows() ? folder :
                Directory.CreateSymbolicLink(Path.Combine(root.FullName, "alias"), folder).FullName;
            var register = new OfflineRegister(Path.Combine(alias, "pos.db"), profile);
            var now = DateTimeOffset.UtcNow;
            var sale = new CashSale(Guid.CreateVersion7(), now, null, 10,
                [new RetailItem("Cafe", "CAFE", "UN", null, "19059090", null, 0, "5102", "102", "07", "07", 10, 1, 0)]);
            OfflineNote Issue(string path)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = path, Pooling = false }.ToString());
                connection.Open();
                using var tx = connection.BeginTransaction();
                var note = register.IssueInTransaction(tx, sale,
                    new("Rua Teste", "1", "Centro", "Sao Paulo", profile.Municipality, "01001000"),
                    new(now, "Conexao indisponivel"), cert);
                tx.Commit();
                return note;
            }
            Assert.Equal(1, Issue(Path.Combine(folder, "pos.db")).Number);
            var other = Path.Combine(root.CreateSubdirectory("other").FullName, "pos.db");
            Assert.Equal("Different register database", Assert.Throws<InvalidOperationException>(() => Issue(other)).Message);
            Assert.Single(register.Pending());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task RegistrationReusesTheStationAndRejectsARevokedDevice()
    {
        using var dir = new TempDir();
        using var db = Fixtures.SaleDb(dir);
        var fake = new FakeApi();
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        using var api = new ApiClient("https://api.test/v1", tokens, fake);
        var id = NfceContingency.StationId(db);
        var path = "/sync/devices/" + id;
        fake.On("PUT " + path, Body(new { id }));
        await SignedNfce.RegisterTerminalAsync(db, api, " Caixa ");
        await SignedNfce.RegisterTerminalAsync(db, api, "Caixa");
        Assert.Equal(2, fake.Requests.Count);
        foreach (var request in fake.Requests)
        {
            Assert.Equal(path, request.Path);
            var payload = JsonNode.Parse(request.Body)!;
            Assert.Equal("windows", payload["platform"]!.GetValue<string>());
            Assert.Equal("Caixa", payload["name"]!.GetValue<string>());
        }
        fake.On("PUT " + path, 401, """{"code":"device_revoked"}""");
        await Assert.ThrowsAsync<ApiException>(() => SignedNfce.RegisterTerminalAsync(db, api, "Caixa"));
        Assert.Equal(id, NfceContingency.StationId(db));
    }

    [Fact]
    public async Task AChangeBetweenBatchesPreservesTheLocalCatalog()
    {
        using var dir = new TempDir();
        using var db = Fixtures.SaleDb(dir);
        using var cert = Certificate();
        var fake = new FakeApi();
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        using var api = new ApiClient("https://api.test/v1", tokens, fake);
        var store = Guid.CreateVersion7();
        var central = Guid.CreateVersion7();
        var series = Guid.CreateVersion7();
        var terminal = Guid.Parse(NfceContingency.StationId(db));
        var root = $"/fiscal/establishments/{store}";
        var profile = new OfflineProfile(store, series, terminal, 17, 0, Cnpj, "Demo", "mei", "110042490114",
            "3550308", 1, cert.GetCertHashString(HashAlgorithmName.SHA256));
        fake.On($"GET {root}/series/{series}/offline-profile", Body(profile));
        fake.On("GET " + root, Body(new { series = new[] { new { id = central, model = 65, environment = "homologation" } } }));
        db.Execute("UPDATE product SET active=0");
        db.SetMeta("nfce65-item:previous", "saved");
        var writer = new MirrorWriter(db);
        db.InTransaction(() =>
        {
            for (var i = 0; i < 251; i++)
                writer.Upsert("product", Body(new { id = Guid.CreateVersion7(), kind = "product", name = "Item",
                    sku = "SKU" + i, salePrice = "1.00", active = true }));
        });
        var batches = 0;
        fake.On($"POST {root}/homologation/nfce/catalog", (_, body) =>
        {
            var ids = JsonSerializer.Deserialize<Guid[]>(body)!;
            Assert.InRange(ids.Length, 1, 250);
            var item = new RetailItem("Item", "SKU", "UN", null, "19059090", null, 0, "5102", "102", "07", "07", 0, 0, 0);
            return (200, Body(new { revision = 1, ruleRevision = ++batches,
                date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)),
                items = new Dictionary<Guid, RetailItem> { [ids[0]] = item } }).ToJsonString());
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignedNfce.PrepareAsync(db, api, store, series, central,
            new("Rua Teste", "1", "Centro", "Sao Paulo", "", "01001000"), cert));
        Assert.Equal(2, batches);
        Assert.Equal("saved", db.GetMeta("nfce65-item:previous"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false, "reservation_review_required")]
    [InlineData(false, false, "numbering_review_required")]
    public async Task RegisterSurvivesRestartAndLostResponse(bool disconnected, bool planned = false, string? review = null)
    {
        using var dir = new TempDir();
        using var cert = Certificate();
        var fake = new FakeApi();
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        using var api = new ApiClient("https://api.test/v1", tokens, fake);
        var store = Guid.CreateVersion7();
        var central = Guid.CreateVersion7();
        var series = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var root = $"/fiscal/establishments/{store}";
        NfceApi.Routes(fake);
        SavedSale sale;
        using (var db = Fixtures.SaleDb(dir))
        {
            db.Execute("UPDATE product SET active=0 WHERE id<>'p1'");
            db.Execute("UPDATE product SET id=$p WHERE id='p1'", "p", product.ToString());
            db.Execute("UPDATE stock_balance SET product_id=$p WHERE id='b1'", "p", product.ToString());
            db.Execute("UPDATE warehouse SET store_id=$s WHERE id='w1'", "s", store.ToString());
            var terminal = Guid.Parse(NfceContingency.StationId(db));
            var profile = new OfflineProfile(store, series, terminal, 17, 4, Cnpj, "Demo", "mei", "110042490114",
                "3550308", 1, cert.GetCertHashString(HashAlgorithmName.SHA256));
            fake.On($"GET {root}/series/{series}/offline-profile", Body(profile));
            fake.On("GET " + root, Body(new { series = new[] { new { id = central, model = 65, environment = "homologation" } } }));
            var template = new RetailItem("Café 500 g", "CAFE-1", "UN", null, "19059090", null, 0,
                "5102", "102", "07", "07", 0, 0, 0);
            fake.On($"POST {root}/homologation/nfce/catalog", Body(new { revision = 1,
                date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)), items = new Dictionary<Guid, RetailItem> { [product] = template } }));
            await SignedNfce.PrepareAsync(db, api, store, series, central,
                new("Rua Teste", "1", "Centro", "Sao Paulo", "", "01001000"), cert);
            fake.On($"GET {root}/series/{series}/offline-profile", Body(profile with { LastNumber = 2 }));
            await SignedNfce.PrepareAsync(db, api, store, series, central,
                new("Rua Teste", "1", "Centro", "Sao Paulo", "", "01001000"), cert);
            Assert.Equal(profile, SignedNfce.Setup(db)!.Profile);
            fake.On($"POST {root}/homologation/nfce/catalog", Body(new { revision = 2, ruleRevision = 3,
                date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)), items = new Dictionary<Guid, RetailItem>() }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => SignedNfce.PrepareAsync(db, api, store, series, central,
                new("Rua Teste", "1", "Centro", "Sao Paulo", "", "01001000"), cert));
            Assert.Equal(profile, SignedNfce.Setup(db)!.Profile);
            fake.On($"GET {root}/series/{series}/offline-profile", Body(profile with { TerminalId = Guid.CreateVersion7() }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => SignedNfce.PrepareAsync(db, api, store, series, central,
                new("Rua Teste", "1", "Centro", "Sao Paulo", "", "01001000"), cert));
            Assert.Equal(profile, SignedNfce.Setup(db)!.Profile);
            var draft = new SaleDraft();
            draft.Add(SaleStore.ProductByCode(db, "7891000100103", store.ToString())!, 20000);
            draft.AddPayment(new("m1", "Dinheiro", "cash", true, 1), 500, 1000);
            if (planned)
            {
                draft.Customer = new CustomerInfo(Guid.CreateVersion7().ToString(), "Teste", "");
                new MirrorWriter(db).Upsert("payment_method", Body(new { id = "m3", name = "Crediário",
                    kind = "store_credit", maxInstallments = 2, active = true, availableInPos = true }));
                draft.AddPayment(new("m3", "Crediário", "store_credit", false, 2), draft.Totals().Total - 500, 0);
                var term = new PaymentTerm(Guid.CreateVersion7().ToString(), "15/45", [new(15, 50), new(45, 50)]);
                draft.ApplyPlan(term.Review(draft.Payments.Last(), PaymentPlan.IssueDate(DateTimeOffset.Now)));
                Assert.NotNull(draft.Plan);
            }
            else draft.AddPayment(new("m2", "Crédito", "credit_card", false, 6), draft.Totals().Total - 500, 0, 2);
            SavedSale Save(X509Certificate2 credential) => SaleStore.Save(db, draft, store.ToString(), "01", true,
                disconnected: disconnected, certificate: credential);
            if (disconnected)
            {
                var setup = SignedNfce.Setup(db)!;
                db.SetMeta("nfce65_sp", JsonSerializer.Serialize(setup with { Date = setup.Date.AddDays(-1) }, Wire));
                Assert.Throws<InvalidOperationException>(() => Save(cert));
                db.SetMeta("nfce65_sp", JsonSerializer.Serialize(setup, Wire));
                using var wrong = Certificate();
                Assert.Throws<InvalidOperationException>(() => Save(wrong));
                Assert.Equal("0", db.Scalar("SELECT count(*) FROM sales_order"));
                Assert.Equal("0", db.Scalar("SELECT count(*) FROM outbox"));
                Assert.Equal("10.0000", db.Scalar("SELECT quantity FROM stock_balance WHERE id='b1'"));
            }
            sale = Save(cert);
            Assert.Equal("8.0000", db.Scalar("SELECT quantity FROM stock_balance WHERE id='b1'"));
            var engine = new SyncEngine(db, api);
            foreach (var item in engine.Items())
                Assert.Throws<InvalidOperationException>(() => engine.Discard(item.Id));
        }
        using var original = LocalDb.Open(dir.File("sale.db"));
        var sync = new SyncEngine(original, api);
        var path = root + "/homologation/nfce/contingencies";
        if (!disconnected)
        {
            path = root + "/simulation/documents";
            var beforeReservation = review == "numbering_review_required";
            if (!beforeReservation) fake.On("POST " + path, (_, body) => (201, body));
            if (review != null)
            {
                fake.On("POST " + path + (beforeReservation ? "" : "/*/events"), 409,
                    FakeApi.ProblemBody(review, "Revisão necessária."));
                Assert.Equal(1, await sync.PushAsync());
                Assert.Equal(1, sync.Conflicts());
                Assert.Equal(0, await new SyncEngine(original, api).PushAsync());
                Assert.Single(fake.Posts(path));
                if (beforeReservation) Assert.DoesNotContain(fake.Requests, x => x.Path.EndsWith("/events"));
                Assert.DoesNotContain(fake.Requests, x => x.Path.Contains("/dispatches/"));
                Assert.Equal("8.0000", original.Scalar("SELECT quantity FROM stock_balance WHERE id='b1'"));
                return;
            }
            fake.On("POST " + path + "/*/events", (req, _) => (200,
                Body(new { id = req.RequestUri!.AbsolutePath.Split('/')[^2], saleId = sale.Id, digest = new string('A', 64), status = "validated" }).ToJsonString()));
            var send = $"POST {root}/homologation/dispatches/*";
            fake.On(send, 503, "{}");
            Assert.Equal(1, await sync.PushAsync());
            fake.On(send, (req, _) => (202, Body(new { documentId = req.RequestUri!.AbsolutePath.Split('/')[^1],
                authorizer = "SP65", accessKey = NfceApi.Key }).ToJsonString()));
        }
        else
        {
            var doc = Nfce.OfSale(original, sale.Id)!;
            Assert.Equal("5", doc.Number);
            Assert.Equal(sale.SignedLines, SignedNfce.Printed(original, doc.Id));
            Assert.Contains(sale.SignedLines!, x => Receipt.QrOf(x)?.Contains(doc.AccessKey) == true);
            fake.On("POST " + path, 503, "{}");
            Assert.Equal(1, await sync.PushAsync());
            Assert.Equal("0", original.Scalar("SELECT handed_off FROM nfce_archive"));
            var note = fake.Posts(path).Single().Body;
            var n = JsonSerializer.Deserialize<OfflineNote>(note, Wire)!;
            if (planned)
            {
                Assert.Empty(n.Payments!);
                Assert.Contains("<indPag>1</indPag><tPag>05</tPag>", n.SignedXml);
                Assert.DoesNotContain("<card>", n.SignedXml);
            }
            else Assert.Equal(2, Assert.Single(n.Payments!).Integration);
            Assert.Contains("<vTroco>5.00</vTroco>", n.SignedXml);
            Assert.Contains(sale.SignedLines!, x => x.Contains(planned ? "Crediário" : "Crédito"));
            Assert.Contains(sale.SignedLines!, x => x.Contains("Troco") && x.Contains("5.00"));
            var response = Body(new { n.Id, n.SaleId, digest = "wrong", status = "validated" });
            fake.On("POST " + path, response);
            original.Execute("UPDATE outbox SET next_try_at=NULL");
            Assert.Equal(0, await sync.PushAsync());
            Assert.Equal("0", original.Scalar("SELECT handed_off FROM nfce_archive"));
            sync.Retry(sync.Items().Single(x => x.Status == "conflict").Id);
            response["digest"] = n.Digest;
            fake.On("POST " + path, response);
            var job = $"{root}/homologation/dispatches/{doc.Id}";
            fake.On("GET " + job, Body(new { documentId = n.Id, doc.AccessKey, authorizer = "SP65", status = "authorized", protocol = "123" }));
            fake.On("GET " + job + "/receipt", Body(new { n.Id, n.SaleId, n.SignedXml, n.Digest, protocol = "123" }));
        }
        var station = NfceContingency.StationId(original);
        var pendingId = sync.Items().Single(x => x.Status != "sent").Id;
        original.Execute("VACUUM INTO $file", "file", dir.File("restored.db"));
        using var reopened = LocalDb.Open(dir.File("restored.db"));
        sync = new SyncEngine(reopened, api);
        Assert.Equal("ok", reopened.Scalar("PRAGMA integrity_check"));
        Assert.Equal(station, NfceContingency.StationId(reopened));
        Assert.Equal(pendingId, sync.Items().Single(x => x.Status != "sent").Id);
        Assert.Equal("8.0000", reopened.Scalar("SELECT quantity FROM stock_balance WHERE id='b1'"));
        reopened.Execute("UPDATE outbox SET next_try_at=NULL");
        Assert.Equal(1, await sync.PushAsync());
        Assert.Equal("8.0000", reopened.Scalar("SELECT quantity FROM stock_balance WHERE id='b1'"));
        Assert.Equal("1", reopened.Scalar("SELECT count(*) FROM sales_order"));
        Assert.Single(fake.Posts("/sales-orders"));
        Assert.Single(fake.Posts(path).Select(x => x.Body).Distinct());
        Assert.True(Nfce.OfSale(reopened, sale.Id)!.Waiting);
        if (!disconnected) return;
        Assert.Equal("0", original.Scalar("SELECT handed_off FROM nfce_archive"));
        Assert.Equal("1", reopened.Scalar("SELECT handed_off FROM nfce_archive"));
        Assert.Equal(original.Scalar("SELECT note FROM nfce_archive"), reopened.Scalar("SELECT note FROM nfce_archive"));
        var pending = Nfce.OfSale(reopened, sale.Id)!;
        var check = $"GET {root}/homologation/dispatches/{pending.Id}";
        fake.On(check, Body(new { documentId = pending.Id, pending.AccessKey, authorizer = "SP65",
            status = "review", code = "217", canRecheck = true }));
        Assert.Equal(1, await sync.FollowAsync());
        Assert.Equal("Em revisão", Nfce.OfSale(reopened, sale.Id)!.StatusText);
        fake.On(check, Body(new { documentId = pending.Id, pending.AccessKey, authorizer = "SP65", status = "lookup" }));
        Assert.Equal(0, await sync.FollowAsync());
        reopened.Execute("UPDATE fiscal_document SET json=json_set(json,'$.reviewAfter',0)");
        Assert.Equal(1, await sync.FollowAsync());
        Assert.True(Nfce.OfSale(reopened, sale.Id)!.Waiting);
        fake.On(check, Body(new { documentId = pending.Id, pending.AccessKey, authorizer = "SP65", status = "authorized", protocol = "123" }));
        Assert.Equal(1, await sync.FollowAsync());
        var final = Nfce.OfSale(reopened, sale.Id)!;
        Assert.True(final.Authorized);
        Assert.Empty(final.Message);
        Assert.Contains("Protocolo 123", SignedNfce.Printed(reopened, final.Id)!);
        fake.On(check, Body(new { documentId = final.Id, final.AccessKey, authorizer = "SP65", status = "authorized", cancelStatus = "lookup" }));
        Assert.Equal("cancelling", (await Nfce.RefreshAsync(reopened, api, final.Id)).Status);
        Assert.Null(SignedNfce.Printed(reopened, final.Id));
        fake.On(check, Body(new { documentId = final.Id, final.AccessKey, authorizer = "SP65", status = "cancelled",
            cancelStatus = "cancelled", cancelProtocol = "135260000000002" }));
        Assert.Equal(1, await sync.FollowAsync());
        Assert.Equal("cancelled", Nfce.OfSale(reopened, sale.Id)!.Status);
        Assert.Equal("123", reopened.Scalar("SELECT json_extract(json,'$.protocol') FROM fiscal_document"));
        Assert.Equal("135260000000002", reopened.Scalar("SELECT json_extract(json,'$.cancelProtocol') FROM fiscal_document"));
        Assert.Null(SignedNfce.Printed(reopened, final.Id));
    }
}
