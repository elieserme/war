using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Platform;
using Decisao.Desktop.Core.Sync;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.Sales;

/// <summary>The PDV of this computer at the API (PUT /fiscal/nfce-stations/{id}): its series and what it needs off-line.</summary>
public sealed record NfceStation(string Id, string Name, int Series, string Environment, long NextNumber, string Cnpj, int UfCode,
    string QrCodeUrl, string ConsultUrl, bool Available, string Reason)
{
    public static NfceStation Of(JsonNode node) => new(node.Str("id"), node.Str("name"), node.Int("series"), node.Str("environment"),
        long.TryParse(node.Str("nextNumber"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var next) ? next : 1,
        node.Str("cnpj"), node.Int("ufCode"), node.Str("qrCodeUrl"), node.Str("consultUrl"), node.Bool("available"), node.Str("reason"));
}

/// <summary>The certificate A1 kept on this computer, as the settings show it.</summary>
public sealed record CertificateInfo(string Subject, string Cnpj, DateTimeOffset ValidUntil);

/// <summary>An NFC-e issued here without the internet: what was printed and goes to the API.</summary>
public sealed record ContingencyNote(string SaleId, string StationId, int Series, long Number, string Code, string AccessKey,
    string QrCode, string ConsultUrl, string Environment, DateTimeOffset IssuedAt, DateTimeOffset EnteredAt, string Reason)
{
    /// <summary>The body of POST /sales-orders/{id}/nfce.</summary>
    public JsonObject Body() => new()
    {
        ["contingency"] = new JsonObject
        {
            ["station"] = StationId,
            ["number"] = Number,
            ["code"] = Code,
            ["issuedAt"] = IssuedAt.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            ["enteredAt"] = EnteredAt.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            ["reason"] = Reason,
            ["accessKey"] = AccessKey,
            ["qrCode"] = QrCode,
        },
    };
}

/// <summary>
/// The NFC-e in contingência off-line (docs/12 §4.5, docs/11 §14.6, tpEmis 9). Without the internet
/// the PDV cannot reach the ACBr API, where the certificate signs the notas; so this computer keeps a
/// copy of the certificate A1 (sealed as the session, <see cref="ISecretSealer"/>) and, at a sale made
/// offline, numbers the nota in the series of its own (the API gives it, <see cref="RefreshAsync"/>),
/// makes the access key and the QR code of version 3 off-line (signed with the private key), prints the
/// DANFE "emitida em contingência" and puts the nota in the queue, after the sale: the API sends it to
/// the ACBr API with that key and that QR code when the computer is back online.
/// </summary>
public static class NfceContingency
{
    public const string StationKey = "nfce_station";
    public const string StationIdKey = "nfce_station_id";
    public const string CertificateKey = "nfce_certificate";
    public const string CertificateInfoKey = "nfce_certificate_info";
    public const string SinceKey = "nfce_contingency_since";

    /// <summary>The xJust of the notas (15 to 256 characters).</summary>
    public const string Reason = "Sem conexão com a internet no PDV";

    /// <summary>The status of a nota printed here and not yet at the API (the local fiscal_document).</summary>
    public const string Offline = "offline";

    /// <summary>The outbox item that asks the API to inutilize a number discarded here (docs/11 §14.6).</summary>
    public const string DiscardKind = "nfce_discard";

    /// <summary>POST /fiscal/nfce-stations/{station}/discards; the entity is "station:environment:number".</summary>
    public static string DiscardPath(string entityId) => $"/fiscal/nfce-stations/{entityId.Split(':')[0]}/discards";

    /// <summary>A number of the PDV's series that goes to be inutilized: of the nota printed off-line of a discarded sale.</summary>
    public sealed record DiscardedNumber(string Station, string Environment, int Series, long Number)
    {
        public string EntityId => $"{Station}:{Environment}:{Number.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// The number the discard of a sale (or of its NFC-e request) never sent sends to be inutilized:
    /// the one of the nota printed off-line, or null (no contingency: an NFC-e asked online uses the
    /// numbering of the API). The confirmation of the discard tells it.
    /// </summary>
    public static DiscardedNumber? NumberToDiscard(LocalDb db, string saleId)
    {
        var body = db.Scalar("SELECT body FROM outbox WHERE kind = $kind AND entity_id = $e AND status <> 'sent' ORDER BY created_at LIMIT 1",
            "kind", Nfce.Kind, "e", saleId);
        if (body is null || JsonNode.Parse(body)?["contingency"] is not JsonObject contingency)
            return null;
        var station = contingency.Str("station");
        if (station.Length == 0 || !long.TryParse(contingency.Str("number"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            return null;
        // The environment the nota was numbered in: the one printed, or the PDV's
        var printed = db.Scalar("SELECT json FROM fiscal_document WHERE sale_id = $e AND status = $offline LIMIT 1",
            "e", saleId, "offline", Offline);
        var environment = printed is { Length: > 0 } ? Json.Parse(printed).Str("environment") : "";
        if (environment.Length == 0)
            environment = Station(db)?.Environment ?? "homologacao";
        // The series is in the access key (positions 23 to 25)
        var key = contingency.Str("accessKey");
        var series = key.Length == 44 && int.TryParse(key.AsSpan(22, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0;
        return new DiscardedNumber(station, environment, series, number);
    }

    /// <summary>
    /// The nota printed off-line of a sale being discarded (in the transaction of the discard, before
    /// its NFC-e item leaves the queue): its number goes in the queue to be inutilized at the SEFAZ by
    /// the API.
    /// </summary>
    public static void EnqueueDiscard(LocalDb db, string saleId)
    {
        if (NumberToDiscard(db, saleId) is not { } discarded)
            return;
        SyncEngine.Enqueue(db, DiscardKind, discarded.EntityId,
            new JsonObject { ["environment"] = discarded.Environment, ["number"] = discarded.Number });
    }

    /// <summary>The number of an nfce_discard item ("station:environment:number").</summary>
    public static string DiscardNumber(string entityId) => entityId.Split(':') is { Length: 3 } parts ? parts[2] : "";

    static string NextKey(string environment, int series) => $"nfce_next:{environment}:{series}";

    /// <summary>The time of Brasília, as the API writes the dhEmi of the nota: the month of the key and the day of the QR code.</summary>
    static DateTimeOffset Brasilia(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(-3));

    /// <summary>The id of this install at the API (one per company, made once).</summary>
    public static string StationId(LocalDb db)
    {
        var id = db.GetMeta(StationIdKey);
        if (id.Length == 0)
        {
            id = UuidV7.New();
            db.SetMeta(StationIdKey, id);
        }
        return id;
    }

    /// <summary>The PDV as the API last answered, or null.</summary>
    public static NfceStation? Station(LocalDb db) =>
        db.GetMeta(StationKey) is { Length: > 0 } text ? NfceStation.Of(Json.Parse(text)) : null;

    /// <summary>The certificate kept here, or null.</summary>
    public static CertificateInfo? Certificate(LocalDb db)
    {
        if (db.GetMeta(CertificateInfoKey) is not { Length: > 0 } text)
            return null;
        var node = Json.Parse(text);
        return new CertificateInfo(node.Str("subject"), node.Str("cnpj"),
            DateTimeOffset.Parse(node.Str("validUntil"), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The PDV registered (or refreshed) at the API, when this computer keeps a certificate: the series,
    /// the next number (never behind the one used here), the CNPJ, the state and the addresses of the QR
    /// code. The computer is online, so the contingency it was in has ended. A refusal (no fiscal.issue,
    /// an old server) keeps what was kept; no network throws NetworkException, as the push.
    /// </summary>
    public static async Task<NfceStation?> RefreshAsync(LocalDb db, ApiClient api, string name, CancellationToken ct = default)
    {
        db.DeleteMeta(SinceKey);
        if (SignedNfce.Setup(db) != null || db.GetMeta(CertificateKey).Length == 0)
            return null;
        JsonNode? answer;
        try
        {
            answer = await api.CallAsync(HttpMethod.Put, $"/fiscal/nfce-stations/{StationId(db)}", new JsonObject { ["name"] = name }, true, ct)
                .ConfigureAwait(false);
        }
        catch (ApiException e) when (e.Status != 401)
        {
            return Station(db);
        }
        if (answer is not JsonObject obj)
            return Station(db);
        var station = NfceStation.Of(obj);
        db.InTransaction(() =>
        {
            db.SetMeta(StationKey, obj.ToJsonString());
            var key = NextKey(station.Environment, station.Series);
            if (station.NextNumber > (long.TryParse(db.GetMeta(key), out var mine) ? mine : 0))
                db.SetMeta(key, station.NextNumber.ToString(CultureInfo.InvariantCulture));
        });
        return station;
    }

    static readonly Regex CnpjOfSubject = new(@":([0-9A-Z]{14})\b", RegexOptions.CultureInvariant);

    static string Normal(string document) => Regex.Replace(document.ToUpperInvariant(), "[^0-9A-Z]", "");

    /// <summary>The certificate of a .pfx; a CryptographicException when the password is wrong.</summary>
    public static X509Certificate2 Load(byte[] pfx, string password) =>
        X509CertificateLoader.LoadPkcs12(pfx, password,
            OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);

    /// <summary>
    /// Checks the certificate for the company: a private key RSA, within its validity and of the CNPJ of
    /// the company (the root of 8 characters, so a branch's serves). InvalidOperationException with the reason.
    /// </summary>
    public static CertificateInfo Check(X509Certificate2 certificate, string companyCnpj, DateTimeOffset now)
    {
        using var key = certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("O arquivo não tem a chave privada RSA do certificado.");
        if (certificate.NotBefore > now.LocalDateTime || certificate.NotAfter < now.LocalDateTime)
            throw new InvalidOperationException(
                $"O certificado vale de {certificate.NotBefore:dd/MM/yyyy} a {certificate.NotAfter:dd/MM/yyyy}.");
        var match = CnpjOfSubject.Match(certificate.Subject);
        var cnpj = Decisao.Domain.Fiscal.FiscalCertificate.Holder(certificate) ?? (match.Success ? match.Groups[1].Value : "");
        var company = Normal(companyCnpj);
        if (cnpj.Length == 0 || company.Length < 8 || cnpj[..8] != company[..8])
            throw new InvalidOperationException("O certificado não é do CNPJ da empresa.");
        return new CertificateInfo(certificate.GetNameInfo(X509NameType.SimpleName, false), cnpj,
            new DateTimeOffset(certificate.NotAfter));
    }

    /// <summary>Keeps the certificate here (sealed with its password) once checked; the reason when refused.</summary>
    public static CertificateInfo Keep(LocalDb db, ISecretSealer sealer, byte[] pfx, string password, string companyCnpj,
        DateTimeOffset now)
    {
        CertificateInfo info;
        try
        {
            using var certificate = Load(pfx, password);
            info = Check(certificate, companyCnpj, now);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Não foi possível abrir o certificado: confira o arquivo e a senha.");
        }
        var sealedText = sealer.Seal(Convert.ToBase64String(pfx) + "\n" + password, "nfce-certificate:" + Normal(companyCnpj));
        db.InTransaction(() =>
        {
            db.SetMeta(CertificateKey, sealedText);
            db.SetMeta(CertificateInfoKey, new JsonObject
            {
                ["subject"] = info.Subject,
                ["cnpj"] = info.Cnpj,
                ["validUntil"] = info.ValidUntil.ToString("O", CultureInfo.InvariantCulture),
            }.ToJsonString());
        });
        return info;
    }

    /// <summary>Removes the certificate of this computer (the PDV stays at the API, without contingency here).</summary>
    public static void Forget(LocalDb db) => db.InTransaction(() =>
    {
        db.DeleteMeta(CertificateKey);
        db.DeleteMeta(CertificateInfoKey);
    });

    /// <summary>The certificate kept here, opened; null without one (or when this user cannot open it).</summary>
    public static X509Certificate2? Open(LocalDb db, ISecretSealer sealer)
    {
        var sealedText = db.GetMeta(CertificateKey);
        if (sealedText.Length == 0)
            return null;
        try
        {
            var text = sealer.Unseal(sealedText);
            var cut = text.IndexOf('\n', StringComparison.Ordinal);
            return Load(Convert.FromBase64String(text[..cut]), text[(cut + 1)..]);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Why this computer cannot issue an NFC-e off-line now, or null when it can: the certificate kept and
    /// valid, the PDV at the API with the series and the addresses of the state.
    /// </summary>
    public static string? Unready(LocalDb db, DateTimeOffset now)
    {
        if (Certificate(db) is not { } certificate)
            return "Guarde o certificado A1 em Configurações para emitir a NFC-e sem internet.";
        if (certificate.ValidUntil < now)
            return "O certificado A1 guardado neste computador venceu.";
        if (Station(db) is not { } station)
            return "O PDV ainda não foi registrado na API: conecte-se uma vez com o certificado guardado.";
        return station.Available ? null : station.Reason;
    }

    /// <summary>The check digit (module 11) of the 43 first characters of an access key; a letter of the CNPJ weighs its code minus 48.</summary>
    public static int KeyDigit(string body)
    {
        int sum = 0, weight = 2;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            sum += (body[i] - '0') * weight;
            if (++weight > 9)
                weight = 2;
        }
        var rest = sum % 11;
        return rest > 1 ? 11 - rest : 0;
    }

    /// <summary>The access key (44): cUF, AAMM, CNPJ, model 65, series, number, tpEmis 9, cNF and the digit.</summary>
    public static string AccessKey(int uf, DateTimeOffset issued, string cnpj, int series, long number, string code)
    {
        var body = string.Create(CultureInfo.InvariantCulture,
            $"{uf:00}{Brasilia(issued):yyMM}{Normal(cnpj)}65{series:000}{number:000000000}9{code}");
        return body + KeyDigit(body).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The QR code of version 3 off-line (NT 2025.001): the key, the version, the environment (1 produção,
    /// 2 homologação), the day of the issue, the total, the kind and the document of the consumer (empty
    /// when not identified), and the signature RSA-SHA1 of all that with the certificate, in base64.
    /// </summary>
    public static string QrCode(string baseUrl, string key, string environment, DateTimeOffset issued, long total,
        string consumerDocument, Func<string, string> sign)
    {
        var document = Normal(consumerDocument);
        var kind = document.Length switch { 14 => "1", 11 => "2", _ => "" };
        if (kind.Length == 0)
            document = "";
        var data = string.Join('|', key, "3", environment == "producao" ? "1" : "2", Brasilia(issued).ToString("dd", CultureInfo.InvariantCulture),
            MoneyText(total), kind, document);
        return baseUrl + "?p=" + data + "|" + sign(data);
    }

    /// <summary>The signature RSA-SHA1 (PKCS#1 v1.5) of the text with the private key, in base64.</summary>
    public static string Sign(X509Certificate2 certificate, string text)
    {
        using var key = certificate.GetRSAPrivateKey() ?? throw new InvalidOperationException("O certificado não tem a chave privada.");
        return Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
    }

    /// <summary>
    /// The NFC-e off-line of a sale being saved (in the transaction of the caller): the next number of the
    /// series of the PDV, a cNF at random (never the number), the key, the QR code signed; the request goes
    /// in the queue after the sale and the nota is kept here (status offline) to be printed again.
    /// </summary>
    public static ContingencyNote Issue(LocalDb db, NfceStation station, Func<string, string> sign, string saleId, long total,
        string consumerDocument, DateTimeOffset issued)
    {
        var key = NextKey(station.Environment, station.Series);
        var number = Math.Max(station.NextNumber, long.TryParse(db.GetMeta(key), out var mine) ? mine : 1);
        db.SetMeta(key, (number + 1).ToString(CultureInfo.InvariantCulture));
        string code;
        do
            code = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("00000000", CultureInfo.InvariantCulture);
        while (long.Parse(code, CultureInfo.InvariantCulture) == number);
        // The contingency began at the first nota without the internet (until the next sync)
        var since = DateTimeOffset.TryParse(db.GetMeta(SinceKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            && at <= issued ? at : issued;
        db.SetMeta(SinceKey, since.ToString("O", CultureInfo.InvariantCulture));
        issued = issued.AddTicks(-(issued.Ticks % TimeSpan.TicksPerSecond));
        since = since.AddTicks(-(since.Ticks % TimeSpan.TicksPerSecond));
        var accessKey = AccessKey(station.UfCode, issued, station.Cnpj, station.Series, number, code);
        var qr = QrCode(station.QrCodeUrl, accessKey, station.Environment, issued, total, consumerDocument, sign);
        var note = new ContingencyNote(saleId, station.Id, station.Series, number, code, accessKey, qr, station.ConsultUrl,
            station.Environment, issued, since, Reason);
        Nfce.Enqueue(db, saleId, note.Body());
        return note;
    }

    /// <summary>Keeps the nota printed here (until the API answers its document) with the lines of the DANFE.</summary>
    public static void KeepPrinted(LocalDb db, ContingencyNote note, IReadOnlyList<string> lines)
    {
        var json = new JsonObject
        {
            ["id"] = Offline + ":" + note.SaleId,
            ["sourceId"] = note.SaleId,
            ["status"] = Offline,
            ["series"] = note.Series.ToString(CultureInfo.InvariantCulture),
            ["number"] = note.Number.ToString(CultureInfo.InvariantCulture),
            ["accessKey"] = note.AccessKey,
            ["qrCode"] = note.QrCode,
            ["consultUrl"] = note.ConsultUrl,
            ["environment"] = note.Environment,
            ["contingency"] = true,
            ["issuedAt"] = note.IssuedAt.ToString("O", CultureInfo.InvariantCulture),
            ["createdAt"] = SyncEngine.UtcStamp(),
            ["messages"] = new JsonArray(),
            ["receipt"] = new JsonArray(lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
        };
        Nfce.Keep(db, json);
    }

    /// <summary>The lines of the DANFE printed off-line of a sale, while the API has not answered its document; null after.</summary>
    public static List<string>? Printed(LocalDb db, string saleId) =>
        db.Rows("SELECT json FROM fiscal_document WHERE sale_id = $sale AND status = $offline",
            r => Json.Parse(r.GetString(0)).Array("receipt")?.Select(l => Json.Text(l) ?? "").ToList() ?? [],
            "sale", saleId, "offline", Offline) is [var lines] ? lines : null;
}
