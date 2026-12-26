using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private const string PartnerSelect = """
        select p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code,
               p.commission_percent, p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
               (select count(*) from subscription s where s.partner_id = p.id),
               (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id and c.payout_id is null),
               (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id)
        from platform_partner p
        """;

    private static async Task<IResult> ListPartnersAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var q = ctx.Request.Query["q"].ToString().Trim();
        var status = ctx.Request.Query["status"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var p = args.Count;
                where.Add($"(p.name ilike ${p} escape '\\' or p.referral_code ilike ${p} escape '\\' or p.email ilike ${p} escape '\\' or p.document ilike ${p} escape '\\')");
            }
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"p.status = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from platform_partner p {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                {PartnerSelect}
                {whereSql}
                order by p.name, p.id
                limit ${lim} offset ${off}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadPartnerView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetPartnerAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var view = await LoadPartnerViewAsync(conn, id, tok);
            var accounts = new JsonArray();
            var cmd = conn.Sql("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                where partner_id = $1
                order by name
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                accounts.Add((JsonNode)PlatformShared.ReadAccountView(r));

            view["accounts"] = accounts;
            return view;
        }, ct);

        return PlatformShared.JsonOk(detail);
    }

    private static async Task EnsurePartnerExistsAsync(DbSession db, Guid partnerId, CancellationToken ct)
    {
        var exists = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("select exists (select 1 from platform_partner where id = $1)");
            return (bool)(await cmd.ExecuteScalarAsync([partnerId], tok) ?? false);
        }, ct);
        if (!exists)
            throw ProblemException.NotFound("Parceiro não encontrado.");
    }

    private static async Task<JsonObject> LoadPartnerViewAsync(
        NpgsqlConnection conn, Guid partnerId, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var cmd = conn.Sql($"""
            {PartnerSelect}
            where p.id = $1
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([partnerId], cancellationToken: ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound("Parceiro não encontrado.");
        return ReadPartnerView(r);
    }

    private static JsonObject ReadPartnerView(DbDataReader r) => new()
    {
        ["id"] = r.GetGuid(0).ToString(),
        ["kind"] = r.GetString(1),
        ["name"] = r.GetString(2),
        ["document"] = r.IsDBNull(3) ? null : r.GetString(3),
        ["email"] = r.IsDBNull(4) ? null : r.GetString(4),
        ["phone"] = r.IsDBNull(5) ? null : r.GetString(5),
        ["referralCode"] = r.GetString(6),
        ["commissionPercent"] = PlatformShared.FormatMoney(r.GetDecimal(7)),
        ["commissionMonths"] = r.IsDBNull(8) ? (int?)null : r.GetInt32(8),
        ["pixKey"] = r.IsDBNull(9) ? null : r.GetString(9),
        ["status"] = r.GetString(10),
        ["notes"] = r.IsDBNull(11) ? null : r.GetString(11),
        ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(12)),
        ["companies"] = r.GetInt64(13),
        ["balance"] = PlatformShared.FormatMoney(r.GetDecimal(14)),
        ["earned"] = PlatformShared.FormatMoney(r.GetDecimal(15))
    };
}
