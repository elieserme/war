using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Data;

namespace Decisao.Desktop.Core.Sync;

/// <summary>A column of a mirror: its name in the table, the field of the JSON it comes from, and whether it is a boolean.</summary>
public sealed record MirrorColumn(string Name, string Field, bool Bool);

public sealed record MirrorTable(string Entity, IReadOnlyList<MirrorColumn> Columns);

/// <summary>
/// The tables the sync mirrors (docs/12 §3.1, §7): for each entity of GET /v1/sync/changes, its table
/// (the same name), the columns the screens filter by and the field of the JSON each one comes from.
/// A record is kept whole in json, as the API answered it, so a screen reads what it needs from there.
/// </summary>
public static class Mirrors
{
    // entity: column=field:b, ... (field defaults to the column, b is a boolean)
    static readonly string[] Definitions =
    [
        "store: name",
        "warehouse: store_id=storeId, code, name, is_default=isDefault:b, active:b",
        "category: parent_id=parentId, name, active:b",
        "unit: code",
        "brand: name",
        "payment_method: name, kind, available_in_pos=availableInPos:b, active:b",
        "payment_term: name, active:b",
        "product: kind, sku, barcode, name, category_id=categoryId, sale_price=salePrice, active:b",
        "stock_balance: product_id=productId, warehouse_id=warehouseId, store_id=storeId, quantity, available",
        "partner: document, name, active:b",
        "cash_session: store_id=storeId, operator_id=operatorId, status",
        "sales_order: code, status, store_id=storeId, customer_id=customerId, issue_date=issueDate, total, stock_review=stockReview:b",
        "service_order: code, status, store_id=storeId, customer_id=customerId, opened_at=openedAt",
    ];

    /// <summary>Every mirror, in the order of the references (the order of the API).</summary>
    public static IReadOnlyList<MirrorTable> All { get; } = Definitions.Select(Parse).ToArray();

    static readonly Dictionary<string, MirrorTable> ByEntity = All.ToDictionary(m => m.Entity);

    static MirrorTable Parse(string definition)
    {
        var colon = definition.IndexOf(':');
        var columns = definition[(colon + 1)..].Split(',').Select(part =>
        {
            part = part.Trim();
            var isBool = part.EndsWith(":b", StringComparison.Ordinal);
            if (isBool)
                part = part[..^2];
            var eq = part.IndexOf('=');
            return eq > 0 ? new MirrorColumn(part[..eq], part[(eq + 1)..], isBool) : new MirrorColumn(part, part, isBool);
        });
        return new MirrorTable(definition[..colon].Trim(), columns.ToArray());
    }

    public static bool IsMirrored(string entity) => ByEntity.ContainsKey(entity);

    public static MirrorTable Of(string entity) =>
        ByEntity.TryGetValue(entity, out var mirror) ? mirror : throw new ArgumentException($"Entidade sem espelho: {entity}");

    /// <summary>
    /// Empties every mirrored table (a 410 sync_reset: everything loads again), but for the records
    /// made here that still wait in the outbox (pending or refused): the API does not have them yet,
    /// so the reload would not bring them back and the operator would lose sight of them.
    /// </summary>
    public static void Clear(LocalDb db)
    {
        foreach (var mirror in All)
            db.Execute("DELETE FROM " + mirror.Entity + " WHERE id NOT IN (SELECT entity_id FROM outbox WHERE status <> 'sent')");
    }
}

/// <summary>Writes the rows of a page of changes, in the transaction of the caller.</summary>
public sealed class MirrorWriter(LocalDb db)
{
    readonly Dictionary<string, string> upserts = [];

    string UpsertSql(MirrorTable mirror)
    {
        if (upserts.TryGetValue(mirror.Entity, out var sql))
            return sql;
        var names = string.Join(", ", mirror.Columns.Select(c => c.Name));
        var values = string.Join(", ", mirror.Columns.Select(c => "$" + c.Name));
        var sets = string.Concat(mirror.Columns.Select(c => $"{c.Name} = excluded.{c.Name}, "));
        sql = $"INSERT INTO {mirror.Entity} (id, {names}, json) VALUES ($id, {values}, $json) " +
            $"ON CONFLICT (id) DO UPDATE SET {sets}json = excluded.json";
        upserts[mirror.Entity] = sql;
        return sql;
    }

    /// <summary>False when the entity is not one this app keeps (a newer API): it is skipped.</summary>
    public bool Upsert(string entity, JsonObject data)
    {
        if (!Mirrors.IsMirrored(entity))
            return false;
        var mirror = Mirrors.Of(entity);
        var parameters = new List<object?> { "id", (string?)data["id"] ?? "" };
        foreach (var column in mirror.Columns)
        {
            var value = data[column.Field];
            parameters.Add(column.Name);
            parameters.Add(value is null ? null
                : column.Bool ? (value.GetValueKind() == System.Text.Json.JsonValueKind.True ? 1 : 0)
                : Json.Text(value));
        }
        parameters.Add("json");
        parameters.Add(data.ToJsonString());
        db.Execute(UpsertSql(mirror), [.. parameters]);
        return true;
    }

    public bool Delete(string entity, string id)
    {
        if (!Mirrors.IsMirrored(entity))
            return false;
        db.Execute($"DELETE FROM {entity} WHERE id = $id", "id", id);
        return true;
    }
}
