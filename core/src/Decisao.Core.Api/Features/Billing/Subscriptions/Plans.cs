using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static JsonObject BuildPlanView(PlanRow p) => new()
    {
        ["id"] = p.Id.ToString(),
        ["code"] = p.Code,
        ["name"] = p.Name,
        ["description"] = p.Description,
        ["price"] = FormatMoney2(p.Price),
        ["maxUsers"] = p.MaxUsers,
        ["maxStores"] = p.MaxStores,
        ["maxFiscalDocuments"] = p.MaxFiscalDocuments,
        ["active"] = p.Active,
        ["public"] = p.Public,
        ["isDefault"] = p.IsDefault,
        ["sortOrder"] = p.SortOrder
    };

    private sealed record PlanRow(
        Guid Id,
        string Code,
        string Name,
        string? Description,
        decimal Price,
        int? MaxUsers,
        int? MaxStores,
        int? MaxFiscalDocuments,
        bool Active,
        bool Public,
        bool IsDefault,
        int SortOrder);

    private static async Task<PlanRow?> LoadPlanByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid planId, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([planId], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadPlanRow(r) : null;
    }

    private static async Task<PlanRow?> LoadActivePublicPlanByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid planId, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1 and active = true and public = true
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([planId], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadPlanRow(r) : null;
    }

    private static PlanRow ReadPlanRow(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Code: r.GetString(1),
        Name: r.GetString(2),
        Description: r.IsDBNull(3) ? null : r.GetString(3),
        Price: r.GetDecimal(4),
        MaxUsers: r.IsDBNull(5) ? null : r.GetInt32(5),
        MaxStores: r.IsDBNull(6) ? null : r.GetInt32(6),
        MaxFiscalDocuments: r.IsDBNull(7) ? null : r.GetInt32(7),
        Active: r.GetBoolean(8),
        Public: r.GetBoolean(9),
        IsDefault: r.GetBoolean(10),
        SortOrder: r.GetInt32(11));

    private static async Task<string> GetPlanNameAsync(NpgsqlConnection conn, Guid planId, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var cmd = conn.Sql("select name from plan where id = $1", tx);
        return (await cmd.ExecuteScalarAsync([planId], ct) as string) ?? string.Empty;
    }
}
