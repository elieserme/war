using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

// Only account security, query-only POSTs, sync bookkeeping and cancellation are exempt.
internal sealed class AllowedDuringBillingHold;

internal sealed record BillingAccess(string Status, DateTime? DueAt, DateTime? ReadOnlyAt)
{
    internal bool Blocked => Status == "read_only";

    /// <summary>Classifies access at the supplied instant against the outstanding due date.</summary>
    internal static BillingAccess At(DateTime? due, DateTime now)
    {
        if (due == null || now < due) return new("current", null, null);
        var limit = due.Value.AddDays(7);
        return new(now < limit ? "grace" : "read_only", due, limit);
    }
}

internal sealed partial class AuthFlow
{
    /// <summary>Reads the billing state that governs access to this company.</summary>
    private async Task<BillingAccess> BillingState()
    {
        var due = await db.Database.SqlQuery<DateTime?>(
            $"SELECT saas.oldest_unpaid_monthly() AS \"Value\"").SingleAsync(ct);
        return due == null ? new("current", null, null) :
            BillingAccess.At(due, await Billing.MonthlyBilling.Now(db, ct));
    }

    /// <summary>Exposes the current access decision to the client.</summary>
    internal async Task<IResult> AccessStatus() => Results.Ok(await BillingState());
}
