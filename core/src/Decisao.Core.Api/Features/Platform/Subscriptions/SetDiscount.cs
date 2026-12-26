using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> SetDiscountAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "percent", out var percent))
            errors.Add("percent", "Percentual inválido.");
        if (!PlatformShared.TryGetInt(body, "months", out var months))
            errors.Add("months", "Meses inválidos.");

        var off = percent is null or 0m;
        if (!off && !errors.Has("percent"))
        {
            PlatformShared.CheckMoney(errors, "percent", percent, 100m);
            if (!errors.Has("months") && months is < 1 or > 120)
                errors.Add("months", "deve estar entre 1 e 120, ou nulo (sempre)");
        }
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            decimal? newPercent = off ? null : percent;
            DateTimeOffset? newUntil = !off && months.HasValue ? now.AddMonths(months.Value) : null;

            var upd = conn.Sql("""
                update subscription
                set discount_percent = $1, discount_until = $2, updated_at = $3
                where tenant_id = (select tenant_id from public.company where id = $4 and deleted_at is null)
                """, tx);
            await upd.ExecuteAsync([newPercent, newUntil, now, id], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject
            {
                ["percent"] = off ? null : PlatformShared.FormatMoney(percent!.Value)
            };
            if (!off)
                data["months"] = months;
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.discount_changed", "company", id, data, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }
}
