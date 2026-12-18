using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;

namespace Decisao.Desktop.Tests;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

/// <summary>The NFC-e in contingência off-line (docs/12 §4.5): the certificate kept, the key, the QR code signed,
/// the nota numbered with the sale, its DANFE and its way to the API.</summary>
public class ContingencyTests : IDisposable
{
    const string Cnpj = "12345678000199";
    static readonly PaymentMethod Cash = new("m1", "Dinheiro", "cash", true, 1);
    readonly TempDir dir = new();
    readonly LocalDb db;
    readonly FakeApi fake = new();
    readonly ApiClient api;

    public ContingencyTests()
    {
        db = Fixtures.SaleDb(dir);
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        api = new ApiClient("https://api.test/v1", tokens, fake);
    }

    public void Dispose()
    {
        db.Dispose();
        api.Dispose();
        dir.Dispose();
    }

    /// <summary>A certificate A1 of ICP-Brasil's shape ("NAME:CNPJ"), self-signed, in a .pfx with the password.</summary>
    public static byte[] Pfx(string cnpj, string password, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN=MERCADO BOM LTDA:{cnpj}, O=ICP-Brasil", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(from ?? DateTimeOffset.Now.AddDays(-1), until ?? DateTimeOffset.Now.AddYears(1));
        return cert.Export(X509ContentType.Pfx, password);
    }

    static NfceStation Station(long next = 1) => new("st-1", "Caixa 1", 2, "homologacao", next, Cnpj, 35,
        "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode", "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", true, "");

    static JsonObject StationAnswer(long next) => new()
    {
        ["id"] = "st-1", ["name"] = "Caixa 1", ["series"] = 2, ["environment"] = "homologacao", ["nextNumber"] = next, ["cnpj"] = Cnpj,
        ["ufCode"] = 35, ["qrCodeUrl"] = "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode",
        ["consultUrl"] = "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", ["available"] = true, ["reason"] = null,
    };

    [Fact]
    public void TheKeyHasTheCheckDigitOfTheManual()
    {
        // The example of the Manual de Orientação do Contribuinte
        Assert.Equal(5, NfceContingency.KeyDigit("5206043300991100250655012000000780026730161"));
        var key = NfceContingency.AccessKey(35, new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.FromHours(-3)), Cnpj, 2, 7, "12345678");
        Assert.Equal(44, key.Length);
        Assert.StartsWith("3526121234567800019965002000000007912345678", key);
        Assert.Equal(NfceContingency.KeyDigit(key[..43]), key[43] - '0');
    }

    [Fact]
    public void TheCertificateIsKeptOnlyWhenItIsOfTheCompanyAndValid()
    {
        var sealer = new PlainSealer();
        var now = DateTimeOffset.Now;
        Assert.Contains("senha", Assert.Throws<InvalidOperationException>(() =>
            NfceContingency.Keep(db, sealer, Pfx(Cnpj, "certa"), "errada", Cnpj, now)).Message);
        Assert.Contains("CNPJ", Assert.Throws<InvalidOperationException>(() =>
            NfceContingency.Keep(db, sealer, Pfx("99887766000155", "s"), "s", Cnpj, now)).Message);
        Assert.Contains("vale", Assert.Throws<InvalidOperationException>(() =>
            NfceContingency.Keep(db, sealer, Pfx(Cnpj, "s", now.AddYears(-2), now.AddDays(-1)), "s", Cnpj, now)).Message);
        Assert.Null(NfceContingency.Certificate(db));
        // A branch (another CNPJ of the same root) serves
        var info = NfceContingency.Keep(db, sealer, Pfx("12345678000270", "s"), "s", Cnpj, now);
        Assert.Equal("12345678000270", info.Cnpj);
        Assert.StartsWith("plain:", db.GetMeta(NfceContingency.CertificateKey));
        using var opened = NfceContingency.Open(db, sealer);
        Assert.NotNull(opened);
        Assert.True(opened.HasPrivateKey);
        // Another user (another sealer) does not open it
        Assert.Null(NfceContingency.Open(db, new SessionTestsSealer()));
        NfceContingency.Forget(db);
        Assert.Null(NfceContingency.Certificate(db));
    }

    [Fact]
    public void TheQrCodeOfVersion3OffLineIsSignedWithTheCertificate()
    {
        using var cert = NfceContingency.Load(Pfx(Cnpj, "s"), "s");
        var at = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(-3));
        var key = NfceContingency.AccessKey(35, at, Cnpj, 2, 7, "12345678");
        var qr = NfceContingency.QrCode("https://qr.test/qrcode", key, "homologacao", at, 4480, "529.982.247-25",
            text => NfceContingency.Sign(cert, text));
        var data = $"{key}|3|2|05|44.80|2|52998224725";
        Assert.StartsWith("https://qr.test/qrcode?p=" + data + "|", qr);
        var signature = Convert.FromBase64String(qr[(qr.LastIndexOf('|') + 1)..]);
        using var key2 = cert.GetRSAPublicKey()!;
        Assert.True(key2.VerifyData(Encoding.UTF8.GetBytes(data), signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
        // The consumer not identified: empty fields; produção: 1
        Assert.Contains($"{key}|3|1|05|44.80|||", NfceContingency.QrCode("https://qr.test/qrcode", key, "producao", at, 4480, "",
            _ => "assinatura"));
    }

    [Fact]
    public void ASaleOffLineTakesTheNextNumberOfThePdvAndPrintsTheDanfeInContingency()
    {
        using var cert = NfceContingency.Load(Pfx(Cnpj, "s"), "s");
        var draft = new SaleDraft();
        draft.Add(SaleStore.ProductByCode(db, "7891000100103", "s1")!, 20000);
        draft.AddPayment(Cash, draft.Totals().Total, 10000);
        var saved = SaleStore.Save(db, draft, "s1", "03", true, (Station(5), text => NfceContingency.Sign(cert, text)));
        var note = saved.Offline!;
        Assert.Equal(5, note.Number);
        Assert.Equal(2, note.Series);
        Assert.NotEqual("00000005", note.Code);
        Assert.Equal(NfceContingency.AccessKey(35, note.IssuedAt, Cnpj, 2, 5, note.Code), note.AccessKey);
        Assert.Equal(NfceContingency.Reason, note.Reason);
        Assert.True(note.EnteredAt <= note.IssuedAt);
        // The request goes after the sale, with the contingency
        var body = Json.Parse(db.Scalar("SELECT body FROM outbox WHERE kind = 'nfce'")!);
        var cont = body["contingency"]!;
        Assert.Equal("st-1", cont.Str("station"));
        Assert.Equal(5, cont.Int("number"));
        Assert.Equal(note.AccessKey, cont.Str("accessKey"));
        Assert.Contains(note.AccessKey + "|3|2|", cont.Str("qrCode"));
        // The DANFE says it was issued in contingency, pending, with the key and the QR code
        var lines = Receipt.Contingency(new ReceiptInfo("Mercado Bom", "CNPJ 12.345.678/0001-99", "Loja Centro", "Ana", saved.Code, true,
            DateTimeOffset.Now), draft, note);
        Assert.Contains(lines, l => l.Contains("DANFE NFC-e"));
        Assert.Contains(lines, l => l.Contains("EMITIDA EM CONTINGÊNCIA"));
        Assert.Contains(lines, l => l.Contains("Pendente de autorização"));
        Assert.Contains(lines, l => l.Contains("EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO"));
        Assert.Contains(lines, l => l.StartsWith("NFC-e nº 5 Série 2", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Não é documento fiscal"));
        Assert.Equal(note.QrCode, Receipt.QrOf(lines[^1]));
        // The next sale, the next number; the one the API knows never goes back
        draft.Clear();
        draft.Add(SaleStore.ProductByCode(db, "7891000100103", "s1")!);
        draft.AddPayment(Cash, draft.Totals().Total, 0);
        Assert.Equal(6, SaleStore.Save(db, draft, "s1", "03", true, (Station(1), _ => "x")).Offline!.Number);
        Assert.Equal(9, SaleStore.Save(db, draft, "s1", "03", true, (Station(9), _ => "x")).Offline!.Number);
    }

    [Fact]
    public void TheNotaPrintedOffLineIsKeptUntilTheApiAnswersItsDocument()
    {
        var note = new ContingencyNote("sale-1", "st-1", 2, 5, "12345678", NfceApi.Key, "https://qr.test/?p=" + NfceApi.Key,
            "https://consulta.test", "homologacao", DateTimeOffset.Now, DateTimeOffset.Now, NfceContingency.Reason);
        db.Execute("INSERT INTO sales_order (id, code, status, json) VALUES ('sale-1', 'D03-000001', 'completed', '{}')");
        NfceContingency.KeepPrinted(db, note, ["DANFE", "linha"]);
        var doc = Nfce.OfSale(db, "sale-1")!;
        Assert.True(doc.Offline);
        Assert.True(doc.Contingency);
        Assert.Equal("Em contingência", doc.StatusText);
        Assert.False(doc.Waiting);
        Assert.Equal(["DANFE", "linha"], NfceContingency.Printed(db, "sale-1"));
        // The document of the API takes its place
        Nfce.Keep(db, NfceApi.Document("other-sale", "pending"));
        Assert.NotNull(NfceContingency.Printed(db, "sale-1"));
        var answered = NfceApi.Document("sale-1aaaaaaa", "authorized");
        answered["sourceId"] = "sale-1";
        answered["contingency"] = true;
        Nfce.Keep(db, answered);
        Assert.Null(NfceContingency.Printed(db, "sale-1"));
        Assert.True(Nfce.OfSale(db, "sale-1")!.Contingency);
    }

    [Fact]
    public async Task ThePdvIsRegisteredOnlyWithTheCertificateAndKeepsItsNumbers()
    {
        fake.On("PUT /fiscal/nfce-stations/*", StationAnswer(3));
        Assert.Null(await NfceContingency.RefreshAsync(db, api, "PC-1"));
        Assert.Empty(fake.Requests);
        Assert.Equal("Guarde o certificado A1 em Configurações para emitir a NFC-e sem internet.", NfceContingency.Unready(db, DateTimeOffset.Now));
        NfceContingency.Keep(db, new PlainSealer(), Pfx(Cnpj, "s"), "s", Cnpj, DateTimeOffset.Now);
        Assert.Contains("registrado", NfceContingency.Unready(db, DateTimeOffset.Now));
        db.SetMeta(NfceContingency.SinceKey, "2026-12-15T10:00:00.0000000-03:00");
        var station = (await NfceContingency.RefreshAsync(db, api, "PC-1"))!;
        Assert.Equal(2, station.Series);
        Assert.Null(NfceContingency.Unready(db, DateTimeOffset.Now));
        Assert.Equal("", db.GetMeta(NfceContingency.SinceKey));
        var put = fake.Requests.Single(r => r.Method == "PUT");
        Assert.Equal("/fiscal/nfce-stations/" + NfceContingency.StationId(db), put.Path);
        Assert.Equal("PC-1", Json.Parse(put.Body).Str("name"));
        // The numbers used here and not yet at the API are not taken again
        db.SetMeta("nfce_next:homologacao:2", "8");
        await NfceContingency.RefreshAsync(db, api, "PC-1");
        Assert.Equal("8", db.GetMeta("nfce_next:homologacao:2"));
        // Not available at the API: the reason
        var unavailable = StationAnswer(3);
        unavailable["available"] = false;
        unavailable["reason"] = "Emita uma NFC-e online neste ambiente primeiro.";
        fake.On("PUT /fiscal/nfce-stations/*", unavailable);
        await NfceContingency.RefreshAsync(db, api, "PC-1");
        Assert.Equal("Emita uma NFC-e online neste ambiente primeiro.", NfceContingency.Unready(db, DateTimeOffset.Now));
    }

    [Fact]
    public void ADiscardedSaleTakesItsNotaPrintedOffLine()
    {
        using var cert = NfceContingency.Load(Pfx(Cnpj, "s"), "s");
        var draft = new SaleDraft();
        draft.Add(SaleStore.ProductByCode(db, "7891000100103", "s1")!);
        draft.AddPayment(Cash, draft.Totals().Total, 0);
        var saved = SaleStore.Save(db, draft, "s1", "03", true, (Station(), text => NfceContingency.Sign(cert, text)));
        NfceContingency.KeepPrinted(db, saved.Offline!, ["DANFE"]);
        // The confirmation tells the number that goes to be inutilized
        var discarded = NfceContingency.NumberToDiscard(db, saved.Id)!;
        Assert.Equal((saved.Offline!.Series, saved.Offline.Number, "homologacao"), (discarded.Series, discarded.Number, discarded.Environment));
        var engine = new SyncEngine(db, api);
        engine.Discard(db.Scalar("SELECT id FROM outbox WHERE kind = 'sales_order'")!);
        Assert.Null(NfceContingency.Printed(db, saved.Id));
        // Its number goes in the queue to be inutilized at the API
        var number = saved.Offline!.Number.ToString(CultureInfo.InvariantCulture);
        Assert.Equal("1", db.Scalar("SELECT count(*) FROM outbox"));
        Assert.Equal($"nfce_discard st-1:homologacao:{number}", db.Scalar("SELECT kind || ' ' || entity_id FROM outbox"));
        Assert.Equal($$"""{"environment":"homologacao","number":{{number}}}""", db.Scalar("SELECT body FROM outbox"));
        Assert.Equal(number, NfceContingency.DiscardNumber(db.Scalar("SELECT entity_id FROM outbox")!));
        // A sale without a nota off-line has no number to inutilize
        Assert.Null(NfceContingency.NumberToDiscard(db, saved.Id));
    }

    [Fact]
    public async Task TheNumberOfANotaDiscardedIsInutilizedByTheApi()
    {
        using var cert = NfceContingency.Load(Pfx(Cnpj, "s"), "s");
        SavedSale Sell()
        {
            var draft = new SaleDraft();
            draft.Add(SaleStore.ProductByCode(db, "7891000100103", "s1")!);
            draft.AddPayment(Cash, draft.Totals().Total, 0);
            return SaleStore.Save(db, draft, "s1", "03", true, (Station(), text => NfceContingency.Sign(cert, text)));
        }
        var first = Sell();
        var second = Sell();
        var engine = new SyncEngine(db, api);
        // The sales went up; their notas were refused, and the operator discarded them
        fake.On("POST /sales-orders", (request, body) => (201, Json.Parse(body).ToJsonString()));
        fake.On("POST /sales-orders/*/nfce", 422, FakeApi.ProblemBody("fiscal_contingency_key", "A chave não confere."));
        await engine.PushAsync();
        engine.Discard(db.Scalar("SELECT id FROM outbox WHERE kind = 'nfce' AND entity_id = $e", "e", first.Id)!);
        engine.Discard(db.Scalar("SELECT id FROM outbox WHERE kind = 'nfce' AND entity_id = $e", "e", second.Id)!);
        // The first is inutilized; the second is of a nota the API has (its answer was lost): not inutilized, done
        var inutilized = first.Offline!.Number.ToString(CultureInfo.InvariantCulture);
        fake.On("POST /fiscal/nfce-stations/*/discards", (request, body) => Json.Parse(body).Str("number") == inutilized
            ? (201, """{"id": "e1", "kind": "inutilization", "status": "pending"}""")
            : (409, FakeApi.ProblemBody("fiscal_number_used", "O número já é de uma NFC-e.")));
        Assert.Equal(2, await engine.PushAsync());
        Assert.Equal(2, fake.Posts("/fiscal/nfce-stations/st-1/discards").Count());
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM outbox WHERE status <> 'sent'"));
    }

    [Fact]
    public void TheDanfeOfTheApiSaysItWasIssuedInContingency()
    {
        var print = NfceApi.Print("s1", true);
        print["nfce"]!["contingency"] = true;
        var lines = Receipt.OfPrint(print, "Ana");
        Assert.Contains(lines, l => l.Contains("EMITIDA EM CONTINGÊNCIA"));
        Assert.DoesNotContain(lines, l => l.Contains("Pendente de autorização"));
        Assert.DoesNotContain(Receipt.OfPrint(NfceApi.Print("s1", true), "Ana"), l => l.Contains("CONTINGÊNCIA"));
    }
}

/// <summary>A sealer of another user: it never opens what <see cref="PlainSealer"/> sealed.</summary>
sealed class SessionTestsSealer : Decisao.Desktop.Core.Platform.ISecretSealer
{
    public string Seal(string secret, string slot) => "other:" + secret;
    public string Unseal(string sealedText) => throw new CryptographicException("outro usuário");
}
