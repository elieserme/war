using System.Security.Cryptography;
using System.Text;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Tests;

public class SaleMathTests
{
    static LineValues Line(string quantity, string price, string percent = "0") =>
        new(ParseQuantity(quantity), ParseMoney(price), ParsePercent(percent));

    [Fact]
    public void TheTotalsMatchTheApi()
    {
        // The answer of the API for 2 x 33,80 + 2 x 37,93 with R$ 5,00 off: 143,46 - 5,00 = 138,46
        var t = ComputeTotals([Line("2", "33.80"), Line("2", "37.93")], GeneralDiscount.Amount, ParseMoney("5"));
        Assert.Equal("143.46", MoneyText(t.Subtotal));
        Assert.Equal("5.00", MoneyText(t.Discount));
        Assert.Equal("138.46", MoneyText(t.Total));
    }

    [Fact]
    public void DiscountsInPercentFreightAndOther()
    {
        var t = ComputeTotals([Line("3", "10.00", "10")], GeneralDiscount.Percent, ParsePercent("50"), ParseMoney("12.50"), ParseMoney("1"));
        // 30,00 - 3,00 = 27,00; 50% of the items = 13,50; + 13,50 of freight and other
        Assert.Equal(new LineTotal(3000, 300, 2700), t.Lines[0]);
        Assert.Equal(1350, t.General);
        Assert.Equal("27.00", MoneyText(t.Total));
        Assert.Equal("55%", FormatPercent(DiscountPercentOf(t)));
    }

    [Fact]
    public void FractionsAndTheCentsOfFloats()
    {
        Assert.Equal(5, ComputeTotals([Line("0,5", "0.10")], GeneralDiscount.Amount, 0).Total);
        Assert.Equal(30, ComputeTotals([Line("3", "0.10")], GeneralDiscount.Amount, 0).Total);
        Assert.Equal(101, ParseMoney("1.005"));
        Assert.Equal(0, ParseMoney(""));
        // 1,5 kg at 7,99: 11,985 -> 11,99
        Assert.Equal(1199, ComputeTotals([Line("1,5", "7.99")], GeneralDiscount.Amount, 0).Total);
        Assert.Equal(-2, RoundDiv(-15, 10));
    }

    [Fact]
    public void TheTextOfMoney()
    {
        Assert.Equal(1234, ParseMoney("12,34"));
        Assert.Equal(1234, ParseMoney("12.34"));
        Assert.Equal(123456, ParseMoney("R$ 1.234,56"));
        Assert.Equal(123456, ParseMoney("1,234.56"));
        Assert.Equal(123456700, ParseMoney("1.234.567"));
        Assert.Equal(1200, ParseMoney("12"));
        Assert.Equal(-250, ParseMoney("-2,50"));
        Assert.Equal("R$ 1.234,56", FormatMoney(123456));
        Assert.Equal("R$ 1.234.567,00", FormatMoney(123456700));
        Assert.Equal("0,05", FormatMoney(5, false));
        Assert.Equal("-R$ 2,00", FormatMoney(-200));
        Assert.Equal("1.5000", QuantityText(15000));
        Assert.Equal("1,5", FormatQuantity(15000));
        Assert.Equal("2", FormatQuantity(20000));
        Assert.Equal("12.50", PercentText(1250));
        Assert.Throws<FormatException>(() => ParseMoney("12a"));
        Assert.Throws<FormatException>(() => ParseMoney("1-2"));
        Assert.False(TryParseMoney("abc", out _));
    }
}

public class UuidTests
{
    [Fact]
    public void AV7SortsInTheOrderItWasMade()
    {
        var ids = Enumerable.Range(0, 5000).Select(_ => UuidV7.New()).ToList();
        Assert.All(ids, id => Assert.True(UuidV7.IsV7(id), id));
        Assert.Equal(ids.OrderBy(x => x, StringComparer.Ordinal), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.InRange(UuidV7.TimeOf(ids[^1]), now - 5000, now + 5000);
    }

    [Fact]
    public void TheBitsOfTheVersionAndTheVariant()
    {
        var id = UuidV7.ToText(UuidV7.Bytes(0x0123456789AB, 0xABC));
        Assert.StartsWith("01234567-89ab-7abc-", id);
        Assert.Equal(0x0123456789AB, UuidV7.TimeOf(id));
        Assert.True(UuidV7.IsV7(id));
        Assert.False(UuidV7.IsV7("01234567-89ab-4abc-8000-000000000000"));
        Assert.False(UuidV7.IsV7("01234567-89AB-7ABC-8000-000000000000"));
    }
}

public class LocalDbTests
{
    [Fact]
    public void TheSchemaIsMigratedAndKeepsTheMeta()
    {
        using var dir = new TempDir();
        using (var db = LocalDb.Open(dir.File("a.db")))
        {
            db.SetMeta("station", "03");
            Assert.Equal(1, db.NextSequence("sale_number"));
            Assert.Equal(2, db.NextSequence("sale_number"));
            Assert.Equal("wal", db.Scalar("PRAGMA journal_mode"));
            foreach (var mirror in Mirrors.All)
                Assert.Equal("0", db.Scalar($"SELECT count(*) FROM {mirror.Entity}"));
        }
        using (var again = LocalDb.Open(dir.File("a.db")))
            Assert.Equal("03", again.GetMeta("station"));
    }

    [Fact]
    public void AFileOfAnotherAppIsRefusedAndKept()
    {
        using var dir = new TempDir();
        var file = dir.File("lazarus.db");
        using (var other = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + file + ";Pooling=False"))
        {
            other.Open();
            using var create = other.CreateCommand();
            create.CommandText = "CREATE TABLE brand (id TEXT PRIMARY KEY, json TEXT)";
            create.ExecuteNonQuery();
        }
        var e = Assert.Throws<InvalidOperationException>(() => LocalDb.Open(file));
        Assert.Contains("não é um banco deste app", e.Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void TheDataFolderIsNotTheOneOfTheLazarusApp()
    {
        var saved = Environment.GetEnvironmentVariable("DECISAO_DATA_DIR");
        Environment.SetEnvironmentVariable("DECISAO_DATA_DIR", null);
        try
        {
            Assert.Equal("decisao.net", Path.GetFileName(Path.GetDirectoryName(new AppSettings().Dir)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DECISAO_DATA_DIR", saved);
        }
    }

    [Fact]
    public void ATransactionIsAllOrNothing()
    {
        using var dir = new TempDir();
        using var db = LocalDb.Open(dir.File("a.db"));
        Assert.Throws<InvalidOperationException>(() => db.InTransaction(() =>
        {
            db.SetMeta("x", "1");
            throw new InvalidOperationException("no");
        }));
        Assert.Equal("", db.GetMeta("x"));
    }

    [Fact]
    public void TheOutboxRefusesAnUnknownStatus()
    {
        using var dir = new TempDir();
        using var db = LocalDb.Open(dir.File("a.db"));
        Assert.ThrowsAny<Exception>(() => db.Execute(
            "INSERT INTO outbox (id, kind, entity_id, body, status, attempts, created_at) VALUES ('1','partner','e','{}','lost',0,'x')"));
    }

    [Fact]
    public void TheMirrorUpsertsAndSkipsWhatItDoesNotKnow()
    {
        using var dir = new TempDir();
        using var db = LocalDb.Open(dir.File("a.db"));
        var writer = new MirrorWriter(db);
        Assert.True(writer.Upsert("product", Core.Json.Parse("""{"id":"p1","name":"A","active":true,"salePrice":"1.50"}""")));
        Assert.True(writer.Upsert("product", Core.Json.Parse("""{"id":"p1","name":"B","active":false,"salePrice":"2.00"}""")));
        Assert.False(writer.Upsert("spaceship", Core.Json.Parse("""{"id":"x"}""")));
        Assert.Equal("B|0|2.00", db.Scalar("SELECT name || '|' || active || '|' || sale_price FROM product"));
        Assert.Equal("B", db.Products.Single().Name);
        Assert.True(writer.Delete("product", "p1"));
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM product"));
    }
}

public class SettingsTests
{
    [Fact]
    public void TheStationAndTheCompanyAreChecked()
    {
        using var dir = new TempDir();
        var settings = new AppSettings(dir.Path);
        Assert.Equal("01", settings.Station);
        settings.Station = "7";
        Assert.Equal("07", settings.Station);
        settings.Station = "300";
        Assert.Equal("01", settings.Station);
        settings.LastCompany = "../../etc";
        Assert.Equal("", settings.LastCompany);
        settings.LastCompany = "12345678000199";
        Assert.Equal("12345678000199", new AppSettings(dir.Path).LastCompany);
        Assert.Throws<ArgumentException>(() => settings.DatabaseFile("x/y"));
    }
}

public class UpdaterTests
{
    [Fact]
    public void OnlyAManifestSignedByTheKeyIsTaken()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var manifest = Encoding.UTF8.GetBytes("""{"version":"1.2.0"}""");
        var signature = Convert.ToBase64String(key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var pem = key.ExportSubjectPublicKeyInfoPem();
        Assert.True(Updater.Verify(manifest, signature, pem));
        manifest[3] ^= 1;
        Assert.False(Updater.Verify(manifest, signature, pem));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(Updater.Verify(manifest, signature, other.ExportSubjectPublicKeyInfoPem()));
        Assert.False(Updater.Verify(manifest, "not base64", pem));
    }

    [Fact]
    public void OnlyAGreaterVersion()
    {
        Assert.True(Updater.IsNewer("1.2.0", "1.1.9"));
        Assert.True(Updater.IsNewer("1.10.0", "1.9.0"));
        Assert.False(Updater.IsNewer("1.2.0", "1.2.0"));
        Assert.False(Updater.IsNewer("1.1.0", "1.2.0"));
        Assert.False(Updater.IsNewer("x", "1.0.0"));
    }

    [Fact]
    public void TheManifestOfReleaseMjsIsTaken()
    {
        // Signed by tools/release.mjs (Node) with the key of the app: the two sides agree on the format
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var manifest = File.ReadAllBytes(Path.Combine(dir, "latest.json"));
        var signature = File.ReadAllText(Path.Combine(dir, "latest.json.sig"));
        Assert.True(Updater.Verify(manifest, signature, Updater.PublisherKey));
        manifest[^2] ^= 1;
        Assert.False(Updater.Verify(manifest, signature, Updater.PublisherKey));
    }
}

public class SealerTests
{
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void TheDpapiOfThisUserOpensWhatItSealed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is of Windows");
        var sealer = new DpapiSealer();
        var sealedText = sealer.Seal("r1-segredo", "12345678000199");
        Assert.StartsWith("dpapi:", sealedText);
        Assert.DoesNotContain("r1-segredo", sealedText);
        Assert.Equal("r1-segredo", sealer.Unseal(sealedText));
        Assert.Throws<CryptographicException>(() => sealer.Unseal("plain:r1"));
        Assert.IsType<DpapiSealer>(SecretSealer.ForThisSystem());
    }

    /// <summary>The Keychain where there is one (a runner of the CI may have none: then the folder).</summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void TheKeychainOfTheMacOpensWhatItSealed()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "the Keychain is of macOS");
        RoundTrip(new KeychainSealer(), "keychain:", "folder:");
        Assert.IsType<KeychainSealer>(SecretSealer.ForThisSystem());
    }

    [Fact]
    public void TheSecretServiceOfLinuxOpensWhatItSealed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the Secret Service is of Linux");
        RoundTrip(new SecretServiceSealer(), "keyring:", "folder:");
        Assert.IsType<SecretServiceSealer>(SecretSealer.ForThisSystem());
    }

    static void RoundTrip(ISecretSealer sealer, string keyring, string folder)
    {
        // A slot of its own: the test does not touch the session of a real company
        var slot = "test-" + Guid.NewGuid().ToString("N");
        var secret = "r1.\"aspas\" e \\barras\\";
        var sealedText = sealer.Seal(secret, slot);
        Assert.True(sealedText.StartsWith(keyring, StringComparison.Ordinal) || sealedText.StartsWith(folder, StringComparison.Ordinal), sealedText);
        Assert.Equal(secret, sealer.Unseal(sealedText));
        // Sealing again replaces it
        Assert.Equal("r2", sealer.Unseal(sealer.Seal("r2", slot)));
        Assert.Throws<CryptographicException>(() => sealer.Unseal("dpapi:AAAA"));
    }
}
