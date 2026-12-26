using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> ListPartnerPayoutsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerPayoutsCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> CreatePartnerPayoutAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var method = PlatformShared.GetString(body, "method");
        var reference = PlatformShared.GetString(body, "reference");
        var rawPaidAt = PlatformShared.GetString(body, "paidAt");

        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "method", method, 30);
        PlatformShared.CheckText(errors, "reference", reference, 255, required: false);

        var today = PlatformShared.SaoPauloToday();
        var paidAt = today;
        if (!string.IsNullOrWhiteSpace(rawPaidAt))
        {
            if (!DateOnly.TryParseExact(rawPaidAt.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDay))
                errors.Add("paidAt", "Data inválida.");
            else if (parsedDay > today)
                errors.Add("paidAt", "Não pode ser no futuro.");
            else
                paidAt = parsedDay;
        }
        errors.ThrowIfAny();

        var trimmedMethod = method!.Trim();
        var trimmedRef = PlatformShared.BlankNull(reference);
        var payoutId = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            // Serialize payouts before reading the unpaid balance. A second operator must see the first settlement.
            var lockPartner = conn.Sql("select 1 from platform_partner where id = $1 for update", tx);
            if (await lockPartner.ExecuteScalarAsync([id], tok) is null)
                throw ProblemException.NotFound("Parceiro não encontrado.");

            var balCmd = conn.Sql("select coalesce(sum(amount), 0) from partner_commission where partner_id = $1 and payout_id is null", tx);
            var balance = Convert.ToDecimal(await balCmd.ExecuteScalarAsync([id], tok) ?? 0m, CultureInfo.InvariantCulture);
            if (balance <= 0m)
                throw ProblemException.Conflict("nothing_to_pay", "O parceiro não tem saldo de comissões a pagar.");

            var ins = conn.Sql("""
                insert into partner_payout (id, partner_id, amount, paid_at, method, reference, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8)
                """, tx);
            await ins.ExecuteAsync([
                payoutId,
                id,
                balance,
                paidAt,
                trimmedMethod,
                trimmedRef,
                caller.AccountId,
                now
            ], tok);

            await conn.Sql("update partner_commission set payout_id = $1 where partner_id = $2 and payout_id is null", tx).ExecuteAsync([payoutId, id], tok);

            var auditData = new JsonObject
            {
                ["payoutId"] = payoutId.ToString(),
                ["amount"] = PlatformShared.FormatMoney(balance),
                ["method"] = trimmedMethod
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.payout", "partner", id.ToString(), auditData, now, tok);

            var sel = conn.Sql("""
                select o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
                       (select count(*) from partner_commission c where c.payout_id = o.id), a.name
                from partner_payout o
                left join platform_account a on a.id = o.account_id
                where o.id = $1
                """, tx);
            await using var r = await sel.ExecuteReaderAsync([payoutId], cancellationToken: tok);
            await r.ReadAsync(tok);
            return ReadPayoutView(r);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + $"/v1/platform/partners/{id}/payouts";
        return PlatformShared.JsonCreated(created);
    }

    private static async Task<IResult> ListPartnerPayoutsCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cnt = conn.Sql("select count(*) from partner_payout where partner_id = $1");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([partnerId], tok) ?? 0L);

            var cmd = conn.Sql("""
                select o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
                       (select count(*) from partner_commission c where c.payout_id = o.id), a.name
                from partner_payout o
                left join platform_account a on a.id = o.account_id
                where o.partner_id = $1
                order by o.paid_at desc, o.created_at desc
                limit $2 offset $3
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([partnerId, page.Size, page.Offset], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadPayoutView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static JsonObject ReadPayoutView(DbDataReader r) => new()
    {
        ["id"] = r.GetGuid(0).ToString(),
        ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(1)),
        ["paidAt"] = r.GetFieldValue<DateOnly>(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["method"] = r.GetString(3),
        ["reference"] = r.IsDBNull(4) ? null : r.GetString(4),
        ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
        ["commissions"] = r.GetInt64(6),
        ["accountName"] = r.IsDBNull(7) ? null : r.GetString(7)
    };
}
