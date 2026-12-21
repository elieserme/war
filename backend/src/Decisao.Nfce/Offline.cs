using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.Data.Sqlite;

namespace Decisao.Nfce;

public sealed record Contingency(DateTimeOffset EnteredAt,string Reason)
{
    /// <summary>Checks that contingency began no later than the issue time and has a reason.</summary>
    public bool Valid(DateTimeOffset issued) => EnteredAt <= issued && EnteredAt != default &&
        Reason is { Length: >= 15 and <= 256 } && Reason.Trim() == Reason && !Reason.Any(char.IsControl);
}

public sealed record OfflineProfile(Guid StoreId,Guid SeriesId,Guid TerminalId,int Series,int LastNumber,
    string Cnpj,string LegalName,string Regime,string StateRegistration,string Municipality,int Revision,string Fingerprint);
public sealed record RetailItem(string Name,string Sku,string Unit,string? Barcode,string Ncm,string? Cest,int Origin,
    string Cfop,string Csosn,string Pis,string Cofins,decimal Price,decimal Quantity,decimal Discount);
public sealed record CashSale(Guid SaleId,DateTimeOffset IssuedAt,string? Cpf,decimal Total,RetailItem[] Items,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] RetailPayment[]? Payments = null);
public sealed record OfflineNote(Guid Id,Guid SaleId,Guid SeriesId,Guid TerminalId,int Revision,int Number,
    string NumericCode,DateTimeOffset IssuedAt,Contingency Contingency,Street IssuerAddress,string SignedXml,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PaymentDetail[]? Payments = null)
{
    public string Digest => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SignedXml)));
}

// One durable SQLite database per installation. A certificate is supplied only for a new signature.
/// <summary>Binds the SQLite archive to a terminal profile so repeated issuance can recover the original signed note.</summary>
public sealed class OfflineRegister(string databasePath,OfflineProfile profile)
{
    internal Guid StoreId => profile.StoreId;
    private static readonly JsonSerializerOptions Wire = JsonSerializerOptions.Web;
    /// <summary>Checks the terminal profile before using its numbering series.</summary>
    private void Validate()
    {
        if (!Path.IsPathFullyQualified(databasePath) || !Ids.IsV7(profile.TerminalId) || !Ids.IsV7(profile.SeriesId) ||
            !Ids.IsV7(profile.StoreId) || profile.Series is < 1 or > 889 || profile.LastNumber < 0)
            throw new InvalidOperationException("Invalid register");
    }

    /// <summary>Opens the local SQLite archive for this terminal.</summary>
    private SqliteConnection Open()
    {
        Validate();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath,Pooling = false }.ToString());
        db.Open();
        return db;
    }

    /// <summary>Issues or replays a note within a local transaction.</summary>
    public OfflineNote Issue(CashSale sale,Street address,Contingency contingency,X509Certificate2 cert)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred:false);
        var note = IssueInTransaction(tx,sale,address,contingency,cert);
        tx.Commit();
        return note;
    }

    // A host POS can commit the signed archive together with the sale, stock and delivery queue.
    /// <summary>Uses the caller's SQLite transaction so sale, number and signed XML commit together.</summary>
    public OfflineNote IssueInTransaction(SqliteTransaction tx,CashSale sale,Street address,
        Contingency contingency,X509Certificate2 cert)
    {
        var db = tx.Connection ?? throw new InvalidOperationException("No active register transaction");
        Validate();
        if (Path.GetFullPath(db.DataSource) != Path.GetFullPath(databasePath))
        {
            // SQLite resolves symlinked parents such as /var on macOS. Compare both
            // names through the same SQLite VFS without creating a second database.
            if (!File.Exists(databasePath))
                throw new InvalidOperationException("Different register database");
            using var expected = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            expected.Open();
            if (db.DataSource != expected.DataSource)
                throw new InvalidOperationException("Different register database");
        }
        var request = JsonSerializer.Serialize(new { sale,address,contingency },Wire);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS nfce_archive(
              store TEXT NOT NULL, sale TEXT NOT NULL, series TEXT NOT NULL, terminal TEXT NOT NULL,
              number INTEGER NOT NULL, request TEXT NOT NULL, note TEXT NOT NULL, digest TEXT NOT NULL,
              handed_off INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(store,sale), UNIQUE(series,number));
            """;
        cmd.ExecuteNonQuery();
        cmd.Parameters.AddWithValue("$store",profile.StoreId.ToString());
        cmd.Parameters.AddWithValue("$sale",sale.SaleId.ToString());
        cmd.Parameters.AddWithValue("$series",profile.SeriesId.ToString());
        cmd.Parameters.AddWithValue("$terminal",profile.TerminalId.ToString());
        cmd.CommandText = "SELECT request,note,series,terminal FROM nfce_archive WHERE store=$store AND sale=$sale";
        using (var row = cmd.ExecuteReader())
        {
            if (row.Read())
            {
                if (row.GetString(0) != request || row.GetString(2) != profile.SeriesId.ToString() ||
                    row.GetString(3) != profile.TerminalId.ToString()) throw new InvalidOperationException("Sale conflict");
                return JsonSerializer.Deserialize<OfflineNote>(row.GetString(1),Wire)!;
            }
        }
        cmd.CommandText = "SELECT COALESCE(MAX(number),0) FROM nfce_archive WHERE series=$series";
        // The server may know earlier submissions while SQLite still holds unsent numbers. Neither counter may regress.
        var last = Math.Max(profile.LastNumber,Convert.ToInt32(cmd.ExecuteScalar(),CultureInfo.InvariantCulture));
        if (last >= 999999999) throw new InvalidOperationException("Series exhausted");
        var note = Sign(sale,address,contingency,cert,last+1);
        cmd.CommandText = """
            INSERT INTO nfce_archive(store,sale,series,terminal,number,request,note,digest)
            VALUES($store,$sale,$series,$terminal,$number,$request,$note,$digest)
            """;
        cmd.Parameters.AddWithValue("$number",note.Number);
        cmd.Parameters.AddWithValue("$request",request);
        cmd.Parameters.AddWithValue("$note",JsonSerializer.Serialize(note,Wire));
        cmd.Parameters.AddWithValue("$digest",note.Digest);
        cmd.ExecuteNonQuery();
        return note;
    }

    /// <summary>Returns archived notes still awaiting server acknowledgment.</summary>
    public IReadOnlyList<OfflineNote> Pending()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='nfce_archive'";
        if ((long)cmd.ExecuteScalar()! == 0) return [];
        cmd.CommandText = """
            SELECT note,digest FROM nfce_archive WHERE store=$store AND series=$series AND terminal=$terminal
            AND handed_off=0 ORDER BY number LIMIT 100
            """;
        Bind(cmd);
        using var reader = cmd.ExecuteReader();
        var notes = new List<OfflineNote>();
        while (reader.Read())
        {
            var note = JsonSerializer.Deserialize<OfflineNote>(reader.GetString(0),Wire)!;
            if (note.Digest != reader.GetString(1)) throw new InvalidDataException("Archive mismatch");
            notes.Add(note);
        }
        return notes;
    }

    /// <summary>Binds the terminal and series identifiers to the SQLite command.</summary>
    private void Bind(SqliteCommand cmd)
    {
        cmd.Parameters.AddWithValue("$store",profile.StoreId.ToString());
        cmd.Parameters.AddWithValue("$series",profile.SeriesId.ToString());
        cmd.Parameters.AddWithValue("$terminal",profile.TerminalId.ToString());
    }

    /// <summary>Marks a note transferred only if the server digest matches the archived XML.</summary>
    public bool Acknowledge(Guid saleId,string serverDigest)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE nfce_archive SET handed_off=1 WHERE store=$store AND series=$series AND terminal=$terminal
            AND sale=$sale AND digest=$digest
            """;
        Bind(cmd);
        cmd.Parameters.AddWithValue("$sale",saleId.ToString());
        cmd.Parameters.AddWithValue("$digest",serverDigest);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>Builds and signs the contingency note from the saved sale and terminal profile.</summary>
    private OfflineNote Sign(CashSale sale,Street address,Contingency contingency,X509Certificate2 cert,int number)
    {
        var when = sale.IssuedAt.ToOffset(TimeSpan.FromHours(-3));
        if (!Ids.IsV7(sale.SaleId) || !contingency.Valid(when) || sale.Items is not { Length: > 0 and <= 500 } ||
            !Regions.Matches("SP",profile.Municipality) || !Cnpj.IsValid(profile.Cnpj) ||
            !string.IsNullOrEmpty(sale.Cpf) && !Cnpj.IsValidCpf(sale.Cpf) || sale.Total <= 0 ||
            when.UtcDateTime < cert.NotBefore.ToUniversalTime() || when.UtcDateTime >= cert.NotAfter.ToUniversalTime() ||
            DateTime.UtcNow >= cert.NotAfter.ToUniversalTime() || DateTime.UtcNow < cert.NotBefore.ToUniversalTime() ||
            FiscalCertificate.Holder(cert) != profile.Cnpj || cert.GetCertHashString(HashAlgorithmName.SHA256) != profile.Fingerprint)
            throw new InvalidOperationException("Invalid contingency or credential");
        var code = RandomNumberGenerator.GetInt32(10000000,100000000);
        while (code == number) code = RandomNumberGenerator.GetInt32(10000000,100000000);
        var numericCode = code.ToString(CultureInfo.InvariantCulture);
        // Constructs the zero-amount tax component for the supported offline profile.
        static object Part(string tax,string code) => new { tax,code,amount = 0,rate = 0,deduction = 0 };
        var items = sale.Items.Select(x =>
        {
            var gross = decimal.Round(x.Price*x.Quantity,2,MidpointRounding.AwayFromZero);
            if (x.Quantity <= 0 || x.Price <= 0 || decimal.Round(x.Quantity,4) != x.Quantity ||
                decimal.Round(x.Price,4) != x.Price || decimal.Round(x.Discount,2) != x.Discount ||
                x.Discount < 0 || x.Discount > gross || x.Cfop is not { Length:4 }) throw new InvalidDataException("Invalid item");
            var product = new { x.Name,x.Sku,x.Unit,x.Barcode,factor = 1 };
            var amounts = new { x.Quantity,unitPrice = x.Price,x.Discount,freight = 0 };
            var tax = new { input = new { amounts },gross,item = new { x.Ncm,x.Cest,x.Origin },
                rule = new { policy = new { x.Cfop } },
                components = new[] { Part("icms",x.Csosn),Part("pis",x.Pis),Part("cofins",x.Cofins) } };
            return new { product,tax };
        }).ToArray();
        // Preserve the original cash-only request when replaying legacy archives.
        var payments = sale.Payments ?? [new RetailPayment(sale.SaleId,"cash",sale.Total,sale.Total,1)];
        var settlement = RetailPayment.Capture(payments,sale.Total);
        var snapshot = new { issuer = new { profile.Cnpj,state = "SP",profile.Municipality,profile.StateRegistration,profile.Regime },
            nfe = new { layout = new Layout(address),settlement,profile.LegalName,numericCode,contingency },
            profile.Series,number,issueDate = DateOnly.FromDateTime(when.DateTime),customerDocument = sale.Cpf,sale.Total,items };
        var doc = new LocalDocument { Id = Ids.New(),Model = "65",Category = "goods",CreatedAt = when.UtcDateTime,
            Request = "{}",Snapshot = JsonSerializer.Serialize(snapshot,Wire) };
        using var key = cert.GetRSAPrivateKey() ?? throw new CryptographicException();
        var xml = new NfeWriter().Write(doc,cert,key);
        return new(doc.Id,sale.SaleId,profile.SeriesId,profile.TerminalId,profile.Revision,number,numericCode,
            when,contingency,address,xml,sale.Payments == null ? null : RetailPayment.Details(payments,sale.Total));
    }
}
