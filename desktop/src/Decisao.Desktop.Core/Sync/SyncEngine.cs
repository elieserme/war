using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;

namespace Decisao.Desktop.Core.Sync;
using Nfce = Decisao.Desktop.Core.Sales.Nfce;

public sealed record OutboxItem(string Id, string Kind, string EntityId, string Status, string Error, string CreatedAt,
    string NextTryAt, int Attempts);

/// <summary>
/// The sync of the local database with the API (docs/12 §3, §5.3), one step at a time and with no
/// task of its own (<see cref="SyncService"/> runs it; the tests drive it):
/// - Pull: GET /v1/sync/changes from the cursor kept, page by page, each page and its cursor in one
///   transaction; a 410 sync_reset empties the mirrors and loads everything again. Then the settings
///   of the company (<see cref="CompanySettings"/>).
/// - Push: the outbox in the order it was made (a new customer before its sale). Sent, the answer of
///   the API (the final code) replaces the local record. A refusal (4xx) stops that item as a
///   conflict, with the message of the API; a failure of the server (5xx, 408, 429) waits longer at
///   each attempt and holds the ones after it, so the order is kept. No network throws
///   NetworkException: the app is offline.
/// </summary>
public sealed class SyncEngine(LocalDb db, ApiClient api)
{
    const string CursorKey = "changes";
    /// <summary>The sales and service orders older than this stay on the server (docs/12 §3.2).</summary>
    const int WindowDays = 90;

    public int PageSize { get; set; } = 500;

    /// <summary>The path of the POST of a kind of the outbox (the NFC-e is of the sale <paramref name="entityId"/>).</summary>
    public static string OutboxPath(string kind, string entityId = "") => kind switch
    {
        "sales_order" => "/sales-orders",
        "service_order" => "/service-orders",
        "partner" => "/partners",
        Nfce.Kind => Nfce.IssuePath(entityId),
        NfceContingency.DiscardKind => NfceContingency.DiscardPath(entityId),
        _ => throw new ArgumentException($"Tipo de envio desconhecido: {kind}"),
    };

    /// <summary>Now in UTC, as the outbox keeps it (sorts as text).</summary>
    public static string UtcStamp(int offsetSeconds = 0) => Json.Iso(DateTimeOffset.UtcNow.AddSeconds(offsetSeconds));

    string Cursor() => db.Scalar("SELECT cursor FROM sync_state WHERE entity = $e", "e", CursorKey) ?? "";

    /// <summary>The last pull that reached the API (UTC, ISO), or "".</summary>
    public string SyncedAt() => db.Scalar("SELECT synced_at FROM sync_state WHERE entity = $e", "e", CursorKey) ?? "";

    const string ResetSales = "sync_reset_sales";

    // The stock page can precede the sale that already consumed it. Wait for the last page,
    // including when a restart interrupted the reload, and only replay the original local sales.
    void RestorePendingStock()
    {
        var ids = db.GetMeta(ResetSales);
        if (ids.Length == 0) return;
        var sales = db.Rows("""
            SELECT store_id, json FROM sales_order
            WHERE id IN (SELECT value FROM json_each($ids))
              AND id IN (SELECT entity_id FROM outbox WHERE kind = 'sales_order' AND status <> 'sent')
              AND json_extract(json, '$.provisional') = 1
            """, r => (Store: r.GetString(0), Sale: Json.Parse(r.GetString(1))), "ids", ids);
        foreach (var (store, sale) in sales)
            SaleStore.TakeStock(db, (sale.Array("items") ?? []).Select(item =>
                (item.Str("productId"), SaleMath.ParseQuantity(item.Str("quantity")))), store);
        db.DeleteMeta(ResetSales);
    }

    int ApplyPage(JsonObject page) => db.InTransaction(() =>
    {
        var writer = new MirrorWriter(db);
        var applied = 0;
        foreach (var change in page.Array("changes") ?? [])
        {
            var entity = change.Str("entity");
            if (change.Str("op") == "delete")
            {
                if (writer.Delete(entity, change.Str("id")))
                    applied++;
            }
            else if (change?["data"] is JsonObject data && writer.Upsert(entity, data))
                applied++;
        }
        if (!page.Bool("more")) RestorePendingStock();
        // The cursor goes with the rows it read: a page is applied whole or not at all
        db.Execute("INSERT INTO sync_state (entity, cursor, synced_at) VALUES ($e, $c, $at) " +
            "ON CONFLICT (entity) DO UPDATE SET cursor = excluded.cursor, synced_at = excluded.synced_at",
            "e", CursorKey, "c", page.Str("cursor"), "at", UtcStamp());
        return applied;
    });

    void ForgetOld()
    {
        // Out of the window of the API: not deleted there, so forgotten here; never one still to send
        var day = DateTime.Now.AddDays(-WindowDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        db.Execute("DELETE FROM sales_order WHERE issue_date < $day " +
            "AND id NOT IN (SELECT entity_id FROM outbox WHERE status <> 'sent')", "day", day);
        db.Execute("DELETE FROM service_order WHERE status IN ('delivered', 'cancelled') AND opened_at < $at " +
            "AND id NOT IN (SELECT entity_id FROM outbox WHERE status <> 'sent')", "at", UtcStamp(-WindowDays * 86400));
        db.Execute("DELETE FROM fiscal_document WHERE created_at < $at AND json_extract(json,'$.nextStore') IS NULL", "at", UtcStamp(-WindowDays * 86400));
        // What went up that long ago: the body of every sale would stay here forever
        db.Execute("DELETE FROM outbox WHERE status = 'sent' AND sent_at < $at", "at", UtcStamp(-WindowDays * 86400));
    }

    /// <summary>The changes since the last pull, applied; how many.</summary>
    public async Task<int> PullAsync(CancellationToken ct = default)
    {
        var applied = 0;
        var since = Cursor();
        var reset = false;
        bool more;
        do
        {
            var path = $"/sync/changes?limit={PageSize}";
            if (since.Length > 0)
                path += "&since=" + Uri.EscapeDataString(since);
            JsonNode? page;
            try
            {
                page = await api.GetAsync(path, ct).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.Status == 410 && !reset)
            {
                // The scope changed (a store, a permission) or the cursor is of another version: all again
                reset = true;
                db.InTransaction(() =>
                {
                    db.SetMeta(ResetSales, db.Scalar(
                        "SELECT json_group_array(entity_id) FROM outbox WHERE kind = 'sales_order' AND status <> 'sent'") ?? "[]");
                    Mirrors.Clear(db);
                    db.Execute("DELETE FROM sync_state WHERE entity = $e", "e", CursorKey);
                });
                since = "";
                more = true;
                continue;
            }
            if (page is not JsonObject obj)
                throw new FormatException("A API respondeu as mudanças num formato inesperado.");
            applied += ApplyPage(obj);
            since = obj.Str("cursor");
            more = obj.Bool("more");
        } while (more);
        ForgetOld();
        await CompanySettings.RefreshAsync(db, api, ct).ConfigureAwait(false);
        return applied;
    }

    /// <summary>Puts a record made here in the queue (sales_order, service_order or partner), in the transaction of the caller.</summary>
    public static void Enqueue(LocalDb db, string kind, string entityId, JsonObject body)
    {
        OutboxPath(kind, entityId);
        db.Execute("INSERT INTO outbox (id, kind, entity_id, body, status, attempts, created_at) " +
            "VALUES ($id, $kind, $entity, $body, 'pending', 0, $at)",
            "id", UuidV7.New(), "kind", kind, "entity", entityId, "body", body.ToJsonString(), "at", UtcStamp());
    }

    void MarkSent(OutboxItem item, JsonNode? answer) => db.InTransaction(() =>
    {
        // The record as the API keeps it: the final code instead of the provisional one. An NFC-e is no
        // mirror: its document is kept to be followed (Nfce)
        if (item.Kind == Nfce.Kind)
        {
            if (answer is JsonObject document)
            {
                SignedNfce.Confirm(db, document);
                Nfce.Keep(db, document);
            }
        }
        else if (item.Kind == NfceContingency.DiscardKind)
        {
            // The inutilização at the API: nothing kept here
        }
        else if (answer is JsonObject record)
            new MirrorWriter(db).Upsert(item.Kind, record);
        db.Execute("UPDATE outbox SET status = 'sent', sent_at = $at, error = NULL, attempts = attempts + 1 WHERE id = $id",
            "at", UtcStamp(), "id", item.Id);
    });

    /// <summary>The NFC-e of the sale already at the API, kept and the item sent; false when not found (or not readable).</summary>
    async Task<bool> FoundNfceAsync(OutboxItem item, CancellationToken ct)
    {
        try
        {
            if (await Nfce.FindAsync(db, api, item.EntityId, ct).ConfigureAwait(false) is null)
                return false;
        }
        catch (ApiException e) when (e.Status != 401)
        {
            return false;
        }
        MarkSent(item, null);
        return true;
    }

    /// <summary>The NFC-e still waiting at the ACBr API asked again (<see cref="Nfce.FollowAsync"/>), and the PDV of the
    /// contingency refreshed (<see cref="NfceContingency.RefreshAsync"/>).</summary>
    public async Task<int> FollowAsync(CancellationToken ct = default)
    {
        var changed = await Nfce.FollowAsync(db, api, ct).ConfigureAwait(false);
        await NfceContingency.RefreshAsync(db, api, Environment.MachineName, ct).ConfigureAwait(false);
        return changed;
    }

    static string ConflictMessage(OutboxItem item, ApiException error)
    {
        if (item.Kind != "sales_order" || error.Status != 409) return error.FullMessage;
        var guidance = error.Code switch
        {
            "insufficient_stock" => "Estoque insuficiente. Confira o saldo e reenvie a mesma venda após a reposição.",
            "payment_schedule_changed" => "Parcelamento divergente. Confira a condição e os vencimentos com o responsável. Preserve a venda original e não repita a cobrança.",
            "cash_session_review" => "Confira o caixa da venda com o responsável pelo fechamento. Não registre outra venda nem altere a data original.",
            _ => null
        };
        return guidance == null ? error.FullMessage : guidance + Environment.NewLine + error.FullMessage;
    }

    void MarkConflict(OutboxItem item, ApiException e) =>
        db.Execute("UPDATE outbox SET status = 'conflict', error = $error, attempts = attempts + 1 WHERE id = $id",
            "error", ConflictMessage(item, e), "id", item.Id);

    void MarkRetry(OutboxItem item, string error)
    {
        // 5 s, 10 s, 20 s ... up to 5 minutes
        var wait = item.Attempts is > 0 and <= 6 ? 5 << item.Attempts : item.Attempts > 6 ? 300 : 5;
        db.Execute("UPDATE outbox SET attempts = attempts + 1, next_try_at = $next, error = $error WHERE id = $id",
            "next", UtcStamp(Math.Min(wait, 300)), "error", error, "id", item.Id);
    }

    List<OutboxItem> ReadItems(string sql, params object?[] parameters) =>
        db.Rows(sql, r => new OutboxItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? "" : r.GetString(4), r.GetString(5), r.IsDBNull(6) ? "" : r.GetString(6), r.GetInt32(7)), parameters);

    const string ItemColumns = "SELECT id, kind, entity_id, status, error, created_at, next_try_at, attempts FROM outbox ";

    /// <summary>What waits in the outbox, sent; how many went up.</summary>
    public async Task<int> PushAsync(CancellationToken ct = default)
    {
        var sent = 0;
        foreach (var item in ReadItems(ItemColumns + "WHERE status = 'pending' ORDER BY created_at, id"))
        {
            // One waiting for its next attempt holds the ones made after it
            if (item.NextTryAt.Length > 0 && string.CompareOrdinal(item.NextTryAt, UtcStamp()) > 0)
                return sent;
            // The NFC-e of a sale the API refused waits for it (a conflict, fixed and sent again, or discarded)
            if (item.Kind == Nfce.Kind && db.Scalar("SELECT count(*) FROM outbox WHERE kind = 'sales_order' AND entity_id = $e " +
                    "AND status <> 'sent'", "e", item.EntityId) != "0")
                continue;
            var body = JsonNode.Parse(db.Scalar("SELECT body FROM outbox WHERE id = $id", "id", item.Id) ?? "{}");
            try
            {
                var answer = item.Kind == Nfce.Kind && body is JsonObject signed && signed["nextStore"] != null
                    ? await SignedNfce.SendAsync(db, api, item.EntityId, signed, ct).ConfigureAwait(false)
                    : await api.PostAsync(OutboxPath(item.Kind, item.EntityId), body, ct: ct).ConfigureAwait(false);
                MarkSent(item, answer);
                sent++;
            }
            catch (ApiException e) when (e.Status != 401)
            {
                // An NFC-e issued already (the answer of an earlier attempt was lost): the one of the API is followed
                if (item.Kind == Nfce.Kind && body?["nextStore"] == null && e.Code == "fiscal_document_exists" && await FoundNfceAsync(item, ct).ConfigureAwait(false))
                {
                    sent++;
                    continue;
                }
                // A number discarded here that is of a nota at the API (the sale arrived, its answer was lost): not inutilized
                if (item.Kind == NfceContingency.DiscardKind && e.Code == "fiscal_number_used")
                {
                    MarkSent(item, null);
                    sent++;
                    continue;
                }
                // A 401 goes up: nothing goes until the operator signs in again
                if (e.Status is >= 500 or 408 or 429 || e is { Status: 423, Code: "billing_read_only" })
                {
                    MarkRetry(item, e.Message);
                    return sent;
                }
                MarkConflict(item, e);
            }
        }
        return sent;
    }

    public int Pending() => int.Parse(db.Scalar("SELECT count(*) FROM outbox WHERE status = 'pending'") ?? "0", CultureInfo.InvariantCulture);

    public int Conflicts() => int.Parse(db.Scalar("SELECT count(*) FROM outbox WHERE status = 'conflict'") ?? "0", CultureInfo.InvariantCulture);

    /// <summary>The queue: the conflicts, the pending, then the last ones sent, newest first.</summary>
    public List<OutboxItem> Items(int limit = 200) =>
        ReadItems(ItemColumns + "ORDER BY CASE status WHEN 'conflict' THEN 0 WHEN 'pending' THEN 1 ELSE 2 END, created_at DESC LIMIT $limit",
            "limit", limit);

    /// <summary>A conflict goes back to the queue (after the operator fixed what the API refused).</summary>
    public void Retry(string id) =>
        db.Execute("UPDATE outbox SET status = 'pending', next_try_at = NULL, error = NULL WHERE id = $id AND status = 'conflict'", "id", id);

    /// <summary>A record never sent leaves the queue and the local tables.</summary>
    public void Discard(string id)
    {
        var found = ReadItems(ItemColumns + "WHERE id = $id AND status <> 'sent'", "id", id);
        if (found.Count == 0)
            return;
        db.InTransaction(() =>
        {
            if (found[0].Kind is "sales_order" or Nfce.Kind && SignedNfce.Protected(db, found[0].EntityId))
                throw new InvalidOperationException("A NFC-e deve ser conciliada na central fiscal.");
            // Never sent: the record exists only here (an NFC-e asked is only the request; a sale
            // discarded takes its NFC-e along)
            if (found[0].Kind is not (Nfce.Kind or NfceContingency.DiscardKind))
                db.Execute($"DELETE FROM {Mirrors.Of(found[0].Kind).Entity} WHERE id = $id", "id", found[0].EntityId);
            if (found[0].Kind is "sales_order" or Nfce.Kind)
            {
                // A nota printed off-line goes too: its number goes in the queue to be inutilized
                // at the SEFAZ by the API (docs/12 §4.5)
                NfceContingency.EnqueueDiscard(db, found[0].EntityId);
                if (found[0].Kind == "sales_order")
                    db.Execute("DELETE FROM outbox WHERE kind = $kind AND entity_id = $e AND status <> 'sent'",
                        "kind", Nfce.Kind, "e", found[0].EntityId);
                db.Execute("DELETE FROM fiscal_document WHERE sale_id = $e AND status = $offline",
                    "e", found[0].EntityId, "offline", NfceContingency.Offline);
            }
            db.Execute("DELETE FROM outbox WHERE id = $id", "id", id);
        });
    }
}
