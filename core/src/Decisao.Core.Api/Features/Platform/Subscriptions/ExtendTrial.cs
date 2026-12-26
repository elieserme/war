using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> ExtendTrialAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetDateTimeOffset(body, "trialEndsAt", out var trialEndsAt) || trialEndsAt is null)
            throw ProblemException.Invalid("trialEndsAt", "não deve ser nulo");
        if (trialEndsAt.Value <= DateTimeOffset.UtcNow)
            throw ProblemException.Invalid("trialEndsAt", "deve ser uma data futura");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status, period_end from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);

            string status;
            DateTimeOffset? periodEnd;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
                status = r.GetString(0);
                periodEnd = r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1);
            }

            if (periodEnd.HasValue || status == "canceled")
                throw ProblemException.Conflict("not_trialing", "A empresa não está no teste grátis.");

            await PlatformBillingLogic.VoidOpenInvoicesAsync(conn, tx, id, now, tok);

            await conn.Sql("update subscription set trial_ends_at = $1, updated_at = $2 where tenant_id = (select tenant_id from public.company where id = $3 and deleted_at is null)", tx).ExecuteAsync([trialEndsAt.Value, now, id], tok);

            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject { ["trialEndsAt"] = PlatformShared.FormatInstant(trialEndsAt.Value) };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.trial_extended", "company", id, data, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }
}
