using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sync;

namespace Decisao.Desktop.Core.Sales;

/// <summary>An NFC-e of a sale as this computer knows it (the document of the API, docs/11 §14).</summary>
public sealed record NfceDoc(string Id, string SaleId, string Status, string Series, string Number, string AccessKey,
    string QrCode, string ConsultUrl, string Environment, string AuthorizedAt, string Message)
{
    /// <summary>The code of the sale (from the local sales_order), when known.</summary>
    public string SaleCode { get; init; } = "";

    /// <summary>Issued in contingência off-line (docs/12 §4.5): the DANFE says so.</summary>
    public bool Contingency { get; init; }

    /// <summary>Printed here without the internet, not yet at the API (<see cref="NfceContingency"/>).</summary>
    public bool SignedMode { get; init; }
    public bool Offline => Status == NfceContingency.Offline;

    /// <summary>The ACBr API still works on it (sent to the SEFAZ, or a cancellation asked).</summary>
    public bool Waiting => Status is "pending" or "cancelling";

    public bool Authorized => Status == "authorized";

    /// <summary>Refused for good: the operator fixes the registration and asks again.</summary>
    public bool Failed => Status is "rejected" or "denied" or "error";

    public string StatusText => Status switch
    {
        "pending" => "Emitindo",
        "authorized" => "Autorizada",
        "rejected" => "Rejeitada",
        "denied" => "Denegada",
        "error" => SignedMode ? "Em revisão" : "Erro",
        "cancelling" => "Cancelando",
        "cancelled" => "Cancelada",
        NfceContingency.Offline => "Em contingência",
        _ => Status,
    };

    public static NfceDoc Of(JsonNode node)
    {
        var messages = node.Array("messages") ?? [];
        var message = string.Join(" · ", messages.Select(m =>
        {
            var code = m.Str("code");
            var text = m.Str("description");
            var correction = m.Str("correction");
            if (correction.Length > 0)
                text += " " + correction;
            return code.Length > 0 && code != "timeout" ? $"{code}: {text}" : text;
        }).Where(t => t.Trim().Length > 0));
        return new NfceDoc(node.Str("id"), node.Str("sourceId"), node.Str("status"), node.Str("series"), node.Str("number"),
            node.Str("accessKey"), node.Str("qrCode"), node.Str("consultUrl"), node.Str("environment"), node.Str("authorizedAt"),
            message.Trim()) { SignedMode = node["nextStore"] != null, Contingency = node.Bool("contingency") };
    }
}

/// <summary>
/// The NFC-e of the sales of the PDV (docs/12 §4.4, docs/11 §14). The certificate is only at the ACBr
/// API, so the nota is issued online: asked through the outbox right after the sale (kind "nfce", the
/// POST /sales-orders/{id}/nfce), it goes up after the sale itself, at once when online, or when the
/// computer is back online; a computer that keeps the certificate prints it off-line in contingência
/// (<see cref="NfceContingency"/>, docs/11 §14.6). The documents answered are kept in
/// fiscal_document and followed by the sync until final; the receipt of an authorized one comes from
/// GET /sales-orders/{id}/print (<see cref="Receipt.OfPrint"/>).
/// </summary>
public static class Nfce
{
    public const string Kind = "nfce";

    /// <summary>The path of the issue of the sale.</summary>
    public static string IssuePath(string saleId) => $"/sales-orders/{saleId}/nfce";

    /// <summary>Asks the NFC-e of a sale (in the transaction of the caller): it goes after the sale. The body is
    /// empty online, or the contingency of a nota printed off-line (<see cref="NfceContingency.Issue"/>).</summary>
    public static void Enqueue(LocalDb db, string saleId, JsonObject? body = null) =>
        SyncEngine.Enqueue(db, Kind, saleId, body ?? new JsonObject());

    /// <summary>Keeps a document of the API (insert or update).</summary>
    public static NfceDoc Keep(LocalDb db, JsonNode document)
    {
        var doc = NfceDoc.Of(document);
        if (doc.Id.Length == 0 || doc.SaleId.Length == 0)
            throw new FormatException("A API respondeu a NFC-e num formato inesperado.");
        db.Execute("INSERT INTO fiscal_document (id, sale_id, status, created_at, json) VALUES ($id, $sale, $status, $at, $json) " +
            "ON CONFLICT (id) DO UPDATE SET status = excluded.status, json = excluded.json",
            "id", doc.Id, "sale", doc.SaleId, "status", doc.Status,
            "at", document.Str("createdAt") is { Length: > 0 } at ? at : SyncEngine.UtcStamp(), "json", document.ToJsonString());
        // The document of the API replaces the nota printed off-line
        if (!doc.Offline)
            db.Execute("DELETE FROM fiscal_document WHERE sale_id = $sale AND status = $offline",
                "sale", doc.SaleId, "offline", NfceContingency.Offline);
        return doc;
    }

    static List<NfceDoc> Read(LocalDb db, string where, params object?[] parameters) =>
        db.Rows("SELECT f.json, coalesce(s.code, '') FROM fiscal_document f LEFT JOIN sales_order s ON s.id = f.sale_id " + where,
            r => NfceDoc.Of(Json.Parse(r.GetString(0))) with { SaleCode = r.GetString(1) }, parameters);

    /// <summary>The latest NFC-e of a sale, or null.</summary>
    public static NfceDoc? OfSale(LocalDb db, string saleId) =>
        Read(db, "WHERE f.sale_id = $sale ORDER BY f.created_at DESC LIMIT 1", "sale", saleId).FirstOrDefault();

    /// <summary>The NFC-e of the sales, newest first.</summary>
    public static List<NfceDoc> Recent(LocalDb db, int limit = 200) =>
        Read(db, "ORDER BY f.created_at DESC LIMIT $limit", "limit", limit);

    /// <summary>The request still in the outbox for the sale: (pending or conflict, the error), or null once sent.</summary>
    public static (string Status, string Error)? Queued(LocalDb db, string saleId) =>
        db.Rows("SELECT status, coalesce(error, '') FROM outbox WHERE kind = $kind AND entity_id = $sale AND status <> 'sent' " +
                "ORDER BY created_at DESC LIMIT 1",
            r => (r.GetString(0), r.GetString(1)), "kind", Kind, "sale", saleId) is [var item] ? item : null;

    /// <summary>The sales with an NFC-e asked and not yet sent (they have no document here).</summary>
    public static List<(string SaleId, string SaleCode, string Status, string Error)> InQueue(LocalDb db) =>
        db.Rows("SELECT o.entity_id, coalesce(s.code, ''), o.status, coalesce(o.error, '') FROM outbox o " +
                "LEFT JOIN sales_order s ON s.id = o.entity_id WHERE o.kind = $kind AND o.status <> 'sent' ORDER BY o.created_at DESC",
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)), "kind", Kind);

    /// <summary>Asks the ACBr API again now (POST /fiscal-documents/{id}/refresh) and keeps the answer.</summary>
    public static async Task<NfceDoc> RefreshAsync(LocalDb db, ApiClient api, string id, CancellationToken ct = default)
    {
        if (SignedNfce.Read(db, id) is { } doc)
            return await SignedNfce.RefreshAsync(db, api, doc, ct).ConfigureAwait(false);
        var answer = await api.PostAsync($"/fiscal-documents/{id}/refresh", null, ct: ct).ConfigureAwait(false)
            ?? throw new FormatException("A API não respondeu a NFC-e.");
        return Keep(db, answer);
    }

    /// <summary>The live NFC-e of a sale at the API (after a 409: it was issued, the answer lost), kept; null without one.</summary>
    public static async Task<NfceDoc?> FindAsync(LocalDb db, ApiClient api, string saleId, CancellationToken ct = default)
    {
        var list = await api.GetAsync($"/fiscal-documents?sourceId={saleId}&kind={Kind}&size=5", ct).ConfigureAwait(false) as JsonArray;
        var live = list?.FirstOrDefault(d => d.Str("status") is "pending" or "authorized" or "cancelling") ?? list?.FirstOrDefault();
        return live is null ? null : Keep(db, live);
    }

    /// <summary>The documents still waiting (of the last day) asked again; how many changed. A refusal of
    /// one (a 404, a 403) leaves it; no network throws NetworkException, as the push.</summary>
    public static async Task<int> FollowAsync(LocalDb db, ApiClient api, CancellationToken ct = default)
    {
        var changed = 0;
        var waiting = db.Rows("""
            SELECT id, status FROM fiscal_document
            WHERE (status IN ('pending', 'cancelling') AND (created_at > $since OR json_extract(json,'$.nextStore') IS NOT NULL))
               OR (status='error' AND json_extract(json,'$.nextStore') IS NOT NULL
                   AND coalesce(json_extract(json,'$.reviewAfter'),0) BETWEEN 0 AND unixepoch())
            """,
            r => (r.GetString(0), r.GetString(1)), "since", SyncEngine.UtcStamp(-86400));
        foreach (var (id, status) in waiting)
        {
            try
            {
                if ((await RefreshAsync(db, api, id, ct).ConfigureAwait(false)).Status != status)
                    changed++;
            }
            catch (ApiException e) when (e.Status != 401)
            {
            }
        }
        return changed;
    }

    /// <summary>
    /// Waits for the NFC-e of a sale just saved (the PDV): the sync sends it (<paramref name="wake"/>),
    /// then the document is asked again every <paramref name="every"/> until final or
    /// <paramref name="timeout"/>. Null when it did not reach the API in time (offline: it goes later);
    /// a refusal of the request (a conflict of the outbox) throws InvalidOperationException with its reason.
    /// </summary>
    public static async Task<NfceDoc?> WaitAsync(Func<LocalDb> open, ApiClient api, string saleId, Action wake, TimeSpan timeout,
        TimeSpan every, CancellationToken ct = default)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        wake();
        NfceDoc? doc = null;
        while (true)
        {
            using (var db = open())
            {
                if (Queued(db, saleId) is { Status: "conflict" } refused)
                    throw new InvalidOperationException(refused.Error.Length > 0 ? refused.Error : "A API recusou a NFC-e.");
                doc = OfSale(db, saleId);
                if (doc is { Waiting: true } && DateTimeOffset.UtcNow + every < until)
                {
                    try
                    {
                        await Task.Delay(every, ct).ConfigureAwait(false);
                        doc = await RefreshAsync(db, api, doc.Id, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is NetworkException or ApiException { Status: not 401 })
                    {
                    }
                }
            }
            if (doc is { Waiting: false } || DateTimeOffset.UtcNow + every >= until)
                return doc;
            if (doc is null)
                await Task.Delay(every / 2, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The data of the receipt of the sale (GET /sales-orders/{id}/print), with the NFC-e when authorized.</summary>
    public static async Task<JsonObject> PrintDataAsync(ApiClient api, string saleId, CancellationToken ct = default) =>
        await api.GetAsync($"/sales-orders/{saleId}/print", ct).ConfigureAwait(false) as JsonObject
        ?? throw new FormatException("A API não respondeu os dados do cupom.");
}
