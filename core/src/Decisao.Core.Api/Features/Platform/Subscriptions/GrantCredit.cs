using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> GrantCreditAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "amount", out var amount))
            errors.Add("amount", "Valor inválido.");
        else
            PlatformShared.CheckMoney(errors, "amount", amount, 100_000m);

        var reason = PlatformShared.GetString(body, "reason");
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmedReason = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            var ins = conn.Sql("""
                insert into company_credit (id, company_id, amount, reason, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6)
                """, tx);
            await ins.ExecuteAsync([Guid.CreateVersion7(), id, amount!.Value, trimmedReason, caller.AccountId, now], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject
            {
                ["amount"] = PlatformShared.FormatMoney(amount.Value),
                ["reason"] = trimmedReason
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "credit.granted", "company", id, data, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }
}
