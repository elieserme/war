using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sync;
using Decisao.Domain.Fiscal;
using Decisao.Nfce;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Decisao.Desktop.Core.Sales;

public sealed record SignedSetup(OfflineProfile Profile, Guid Central, Street Address, DateOnly Date, int Count);

public static class SignedNfce
{
    const string Key = "nfce65_sp";
    static readonly JsonSerializerOptions Wire = JsonSerializerOptions.Web;
    static string Root(Guid store) => $"/fiscal/establishments/{store}";
    static JsonObject Body(object value) => JsonSerializer.SerializeToNode(value, Wire)!.AsObject();
    static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(-3)).DateTime);

    public static SignedSetup? Setup(LocalDb db) => db.GetMeta(Key) is { Length: > 0 } data
        ? JsonSerializer.Deserialize<SignedSetup>(data, Wire) ?? throw new InvalidDataException() : null;

    public static async Task RegisterTerminalAsync(LocalDb db, ApiClient api, string name, CancellationToken ct = default)
    {
        // Registration precedes series assignment. Retrying must use the same installation ID.
        var id = NfceContingency.StationId(db);
        var body = new JsonObject
        {
            ["platform"] = "windows",
            ["name"] = name.Trim(),
            ["pending"] = new SyncEngine(db, api).Pending()
        };
        var response = await api.CallAsync(HttpMethod.Put, "/sync/devices/" + id, body, true, ct);
        if (response?.Str("id") != id || response["revokedAt"] != null)
            throw new InvalidOperationException("O servidor não confirmou o cadastro ativo desta estação.");
    }

    public static async Task PrepareAsync(LocalDb db, ApiClient api, Guid store, Guid series, Guid central,
        Street address, X509Certificate2 cert, CancellationToken ct = default)
    {
        var root = Root(store);
        var profile = (await api.GetAsync($"{root}/series/{series}/offline-profile", ct))?.Deserialize<OfflineProfile>(Wire);
        if (profile == null || profile.LastNumber is < 0 or > 999999999 || profile.StoreId != store || profile.SeriesId != series ||
            profile.TerminalId.ToString() != NfceContingency.StationId(db) ||
            profile.Fingerprint != cert.GetCertHashString(HashAlgorithmName.SHA256) || FiscalCertificate.Holder(cert) != profile.Cnpj)
            throw new InvalidOperationException("Confira a série do terminal, o estabelecimento e o certificado A1.");
        if ((await api.GetAsync(root, ct))?["series"]?.AsArray().Any(x => x.Str("id") == central.ToString() &&
            x?["terminalId"] == null && x?["model"]?.GetValue<int>() == 65 && x.Str("environment") == "homologation") != true)
            throw new InvalidOperationException("Informe a série central de homologação do modelo 65.");
        if (new[] { address.Name, address.Number, address.City, address.District }.Any(string.IsNullOrWhiteSpace)
            || address.Zip.Length != 8 || !address.Zip.All(char.IsAsciiDigit))
            throw new InvalidOperationException("Preencha o endereço do emitente e os oito dígitos do CEP.");
        var day = Day(DateTimeOffset.UtcNow);
        var items = new Dictionary<Guid, RetailItem>();
        long? ruleRevision = null;
        foreach (var batch in db.Rows("SELECT id FROM product WHERE active=1", r => Guid.Parse(r.GetString(0))).Chunk(250))
        {
            var result = await api.PostAsync(root + "/homologation/nfce/catalog", JsonSerializer.SerializeToNode(batch), ct: ct);
            var revision = result?["ruleRevision"]?.GetValue<long>() ?? 0;
            ruleRevision ??= revision;
            if (ruleRevision != revision || result?["date"]?.Deserialize<DateOnly>() != day || result?["revision"]?.GetValue<int>() != profile.Revision ||
                result?["items"]?.Deserialize<Dictionary<Guid, RetailItem>>(Wire) is not { } rows)
                throw new InvalidOperationException("Confira o relógio e atualize o catálogo fiscal.");
            foreach (var entry in rows)
                if (batch.Contains(entry.Key)) items.Add(entry.Key, entry.Value);
        }
        if (items.Count == 0)
            throw new InvalidOperationException("Nenhum produto com regra fiscal compatível. Sincronize e revise o cadastro.");
        var setup = new SignedSetup(profile, central, address with { Municipality = profile.Municipality }, day, items.Count);
        db.InTransaction(() =>
        {
            var previous = Setup(db)?.Profile;
            if (previous?.SeriesId == series && previous.LastNumber > profile.LastNumber)
                setup = setup with { Profile = profile with { LastNumber = previous.LastNumber } };
            db.Execute("DELETE FROM meta WHERE key LIKE 'nfce65-item:%'");
            foreach (var item in items)
                db.SetMeta("nfce65-item:" + item.Key, JsonSerializer.Serialize(item.Value, Wire));
            db.SetMeta(Key, JsonSerializer.Serialize(setup, Wire));
        });
    }

    internal static List<string>? Save(LocalDb db, SignedSetup setup, string store, string saleId, SaleDraft draft,
        DateTimeOffset at, bool disconnected, X509Certificate2? cert)
    {
        var profile = setup.Profile;
        if (profile.StoreId.ToString() != store || profile.TerminalId.ToString() != NfceContingency.StationId(db))
            throw new InvalidOperationException("Atualize o perfil fiscal deste estabelecimento e terminal.");
        var methods = SaleStore.PosPaymentMethods(db).ToDictionary(m => m.Id);
        var payments = draft.Payments.Select(p =>
        {
            var plan = draft.Plan;
            var scheduled = plan != null && plan.PaymentId == p.Id;
            var count = scheduled ? plan!.Dues.Length : p.Installments;
            if (!methods.TryGetValue(p.MethodId, out var method) || p.Received > p.Amount && !method.AllowsChange ||
                scheduled != (method.Kind is "store_credit" or "bank_slip") ||
                method.MaxInstallments > 0 && count > method.MaxInstallments)
                throw new InvalidOperationException("Confira a forma de pagamento da NFC-e.");
            return new RetailPayment(Guid.Parse(p.Id), method.Kind, p.Amount / 100m,
                (p.Received > 0 ? p.Received : p.Amount) / 100m, count);
        }).ToArray();
        var totals = draft.Totals();
        var details = RetailPayment.Details(payments, totals.Total / 100m);
        if (!disconnected)
        {
            var normal = new { id = UuidV7.New(), saleId, model = "65", seriesId = setup.Central,
                destination = "SP", recipient = "consumer", nfe = new { issuerAddress = setup.Address, payments = details } };
            Nfce.Enqueue(db, saleId, Body(new { nextStore = store, normal, eventId = UuidV7.New() }));
            return null;
        }
        if (cert == null || setup.Date != Day(at))
            throw new InvalidOperationException("Guarde o A1 e atualize o catálogo de hoje nas configurações de NFC-e.");
        decimal cumulative = 0, previous = 0;
        var sum = totals.Lines.Sum(x => x.Total);
        var items = draft.Items.Select((item, index) =>
        {
            var data = db.GetMeta("nfce65-item:" + item.ProductId);
            if (data.Length == 0 || JsonSerializer.Deserialize<RetailItem>(data, Wire) is not { } template ||
                template.Name != item.Name || template.Sku != item.Sku)
                throw new InvalidOperationException($"Atualize o cadastro e a regra fiscal de {item.Name}.");
            var line = totals.Lines[index];
            cumulative += line.Total;
            var target = sum == 0 ? 0 : decimal.Round(totals.General * cumulative / sum, 0, MidpointRounding.AwayFromZero);
            var discount = line.Discount + target - previous;
            previous = target;
            return template with { Price = item.UnitPrice / 100m, Quantity = item.Quantity / 10000m, Discount = discount / 100m };
        }).ToArray();
        var cpf = new string(draft.Customer.Document.Where(char.IsAsciiDigit).ToArray());
        var sale = new CashSale(Guid.Parse(saleId), at, cpf.Length == 0 ? null : cpf, totals.Total / 100m, items, payments);
        var tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        var note = new OfflineRegister(Path.GetFullPath(db.File), profile).IssueInTransaction(tx, sale, setup.Address,
            new Contingency(at, "Sem conexão com o servidor do PDV"), cert);
        if (note.SignedXml.Length > 1_000_000)
            throw new InvalidOperationException("O XML da NFC-e supera o limite de envio.");
        var doc = Body(new { id = note.Id, sourceId = saleId, nextStore = store, status = NfceContingency.Offline,
            contingency = true, environment = "homologacao", note.Digest });
        var lines = Render(doc, note.SignedXml, "");
        Nfce.Keep(db, doc);
        Nfce.Enqueue(db, saleId, Body(new { nextStore = store, note }));
        return lines;
    }

    static ApiException Mismatch() => ApiException.FromProblem(409,
        """{"code":"nfce_mismatch","detail":"O retorno fiscal não confere com o documento do PDV."}""");

    public static bool Protected(LocalDb db, string sale) =>
        db.Scalar("SELECT 1 FROM outbox WHERE kind='nfce' AND entity_id=$s AND json_extract(body,'$.nextStore') IS NOT NULL",
            "s", sale) == "1";

    internal static JsonObject? Read(LocalDb db, string id) =>
        db.Scalar("SELECT json FROM fiscal_document WHERE id=$id", "id", id) is { } value &&
        JsonNode.Parse(value) is JsonObject doc && doc["nextStore"] != null ? doc : null;

    public static List<string>? Printed(LocalDb db, string id) => Read(db, id)?["receipt"]?.Deserialize<List<string>>();

    internal static async Task<JsonObject> SendAsync(LocalDb db, ApiClient api, string sale, JsonObject body, CancellationToken ct)
    {
        var store = Guid.Parse(body.Str("nextStore"));
        var root = Root(store);
        if (body["note"] is { } node)
        {
            var note = node.Deserialize<OfflineNote>(Wire)!;
            var doc = Read(db, note.Id.ToString());
            if (doc == null || doc.Str("digest") != note.Digest || note.SaleId.ToString() != sale ||
                doc.Str("sourceId") != sale || doc.Str("nextStore") != store.ToString()) throw Mismatch();
            var reply = await api.PostAsync(root + "/homologation/nfce/contingencies", node, ct: ct);
            if (reply.Str("id") != note.Id.ToString() || reply.Str("saleId") != sale ||
                reply.Str("digest") != note.Digest || reply.Str("status") != "validated") throw Mismatch();
            doc["status"] = "pending";
            return doc;
        }
        var normal = body["normal"]!;
        var id = Guid.Parse(normal.Str("id"));
        var docs = root + "/simulation/documents";
        if (normal.Str("saleId") != sale) throw Mismatch();
        var created = await api.PostAsync(docs, normal, ct: ct);
        if (created.Str("id") != id.ToString() || created.Str("saleId") != sale) throw Mismatch();
        var signed = await api.PostAsync($"{docs}/{id}/events", Body(new { id = body.Str("eventId"), action = "sign" }), ct: ct);
        if (signed.Str("id") != id.ToString() || signed.Str("saleId") != sale ||
            signed.Str("digest").Length != 64 || signed.Str("status") != "validated") throw Mismatch();
        var job = await api.PostAsync($"{root}/homologation/dispatches/{id}", new JsonObject(), ct: ct);
        if (job.Str("documentId") != id.ToString() || job.Str("authorizer") != "SP65") throw Mismatch();
        return Body(new { id, sourceId = sale, nextStore = store, status = "pending", environment = "homologacao",
            digest = signed.Str("digest"), accessKey = job.Str("accessKey") });
    }

    internal static void Confirm(LocalDb db, JsonObject doc)
    {
        if (doc["nextStore"] == null || !doc.Bool("contingency")) return;
        db.Execute("UPDATE nfce_archive SET handed_off=1 WHERE store=$store AND sale=$sale AND digest=$digest",
            "store", doc.Str("nextStore"), "sale", doc.Str("sourceId"), "digest", doc.Str("digest"));
        if (db.Scalar("SELECT changes()") != "1") throw Mismatch();
    }

    internal static async Task<NfceDoc> RefreshAsync(LocalDb db, ApiClient api, JsonObject doc, CancellationToken ct)
    {
        var id = doc.Str("id");
        var path = Root(Guid.Parse(doc.Str("nextStore"))) + "/homologation/dispatches/" + Guid.Parse(id);
        var job = await api.GetAsync(path, ct);
        if (job.Str("documentId") != id || job.Str("authorizer") != "SP65" || job.Str("accessKey") != doc.Str("accessKey"))
            throw Mismatch();
        var status = job.Str("status");
        var authorization = job.Str("protocol");
        if (authorization.Length > 0 && doc.Str("protocol") is { Length: > 0 } saved && saved != authorization)
            throw Mismatch();
        if (status == "cancelled")
        {
            var protocol = job.Str("cancelProtocol");
            if (job.Str("cancelStatus") != "cancelled" || protocol.Length is not (15 or 17) ||
                !protocol.All(char.IsAsciiDigit)) throw Mismatch();
            if (authorization.Length > 0) doc["protocol"] = authorization;
            doc["cancelProtocol"] = protocol;
            doc.Remove("receipt");
        }
        else if (status == "authorized" && job.Str("cancelStatus") is "pending" or "lookup")
        {
            status = "cancelling";
            doc.Remove("receipt");
        }
        else if (status == "authorized")
        {
            var data = await api.GetAsync(path + "/receipt", ct);
            var xml = data.Str("signedXml");
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
            if (data.Str("id") != id || data.Str("saleId") != doc.Str("sourceId") || data.Str("digest") != digest ||
                digest != doc.Str("digest") || data.Str("protocol").Length == 0 ||
                data.Str("protocol") != job.Str("protocol")) throw Mismatch();
            Render(doc, xml, data.Str("protocol"));
            doc["protocol"] = authorization;
            doc["authorizedAt"] = job.Str("checkedAt");
        }
        doc["status"] = status switch { "lookup" or "pending" => "pending", "review" => "error",
            "authorized" or "rejected" or "cancelled" or "cancelling" => status, _ => throw Mismatch() };
        doc.Remove("reviewAfter");
        doc.Remove("messages");
        if (status == "review")
            doc["reviewAfter"] = job?["canRecheck"]?.GetValue<bool>() == false
                ? -1L : DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds();
        if (status is "review" or "rejected")
        {
            var description = status == "review" ? "Autorização em revisão. Consulte a central fiscal antes de emitir outra nota."
                : "NFC-e rejeitada. Confira a venda na central fiscal.";
            doc["messages"] = new JsonArray(Body(new { description, code = job.Str("code") }));
        }
        return db.InTransaction(() => Read(db, id) is { } current &&
            (current.Str("status") == "cancelled" || current.Str("status") == "authorized" && status is not ("cancelled" or "cancelling"))
            ? NfceDoc.Of(current) : Nfce.Keep(db, doc));
    }

    static List<string> Render(JsonObject doc, string xml, string protocol)
    {
        var root = XElement.Parse(xml);
        var ns = root.Name.Namespace;
        var info = root.Element(ns + "infNFe")!;
        string Field(XElement element, string name) => element.Descendants(ns + name).FirstOrDefault()?.Value ?? "";
        var key = info.Attribute("Id")!.Value[3..];
        if (Field(info, "tpAmb") != "2" || Field(info, "mod") != "65" ||
            doc["accessKey"] != null && doc.Str("accessKey") != key) throw Mismatch();
        doc["accessKey"] = key;
        doc["series"] = Field(info, "serie");
        doc["number"] = Field(info, "nNF");
        doc["qrCode"] = Field(root, "qrCode");
        doc["consultUrl"] = Field(root, "urlChave");
        var issuer = info.Element(ns + "emit")!;
        var lines = new List<string>();
        Receipt.Wrap(lines, Field(issuer, "xNome"));
        Receipt.Wrap(lines, "CNPJ " + Field(issuer, "CNPJ") + " IE " + Field(issuer, "IE"));
        Receipt.Wrap(lines, $"{Field(issuer, "xLgr")}, {Field(issuer, "nro")} - {Field(issuer, "xMun")} SP");
        lines.Add("DANFE NFC-e");
        lines.Add(Receipt.Rule);
        foreach (var item in info.Elements(ns + "det"))
        {
            Receipt.Wrap(lines, Field(item, "cProd") + " " + Field(item, "xProd"));
            Receipt.Wrap(lines, $"{Field(item, "qCom")} {Field(item, "uCom")} x {Field(item, "vUnCom")} = {Field(item, "vProd")}");
        }
        var total = info.Element(ns + "total")!;
        lines.Add(Receipt.Spread("Desconto R$", Field(total, "vDesc")));
        lines.Add(Receipt.Spread("TOTAL R$", Field(total, "vNF")));
        foreach (var payment in info.Descendants(ns + "detPag"))
            lines.Add(Receipt.Spread(ContingencyDanfe.PaymentName(Field(payment, "tPag")) + " R$", Field(payment, "vPag")));
        if (info.Element(ns + "pag")?.Element(ns + "vTroco") is { } change)
            lines.Add(Receipt.Spread("Troco R$", change.Value));
        if (protocol.Length > 0) lines.Add("Protocolo " + protocol);
        Receipt.Danfe(lines, "homologacao", doc.Bool("contingency"), protocol.Length == 0, doc.Str("consultUrl"),
            key, Field(info, "CPF"), "", doc.Str("number"), doc.Str("series"), Field(info, "dhEmi"), doc.Str("qrCode"));
        doc["receipt"] = JsonSerializer.SerializeToNode(lines);
        return lines;
    }
}
