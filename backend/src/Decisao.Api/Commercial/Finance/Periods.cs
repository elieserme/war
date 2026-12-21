using System.Globalization;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record PeriodInput(Guid Id, int ExpectedRevision, string? Reason);

internal sealed partial class CatalogService
{
    /// <summary>Normalizes a posting date to its accounting month.</summary>
    private static DateOnly MonthStart(string month) =>
        DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw Invalid("month");

    /// <summary>Projects period status for the accounting calendar.</summary>
    private static object PeriodView(PeriodChange change) => new
    {
        change.Id, change.Month, change.Revision, change.Closed, change.Reason, change.ActorId, change.RecordedAt
    };

    /// <summary>Reads the history of closing and reopening decisions.</summary>
    internal async Task<IResult> PeriodHistory(string month)
    {
        if (!allStores || !(can("ledger.close") || can("ledger.reopen"))) throw Problem(403, "forbidden");
        var first = MonthStart(month);
        var history = await db.Set<PeriodChange>().Where(x => x.Month == first)
            .OrderByDescending(x => x.Revision).ToListAsync(Ct);
        return Results.Ok(history.Select(PeriodView));
    }

    /// <summary>Changes the period lock under the caller's accounting authority.</summary>
    internal async Task<IResult> ChangePeriod(string month, PeriodInput input, bool close)
    {
        Require(close ? "ledger.close" : "ledger.reopen");
        if (!allStores) throw Problem(403, "forbidden");
        var first = MonthStart(month);
        if (!Ids.IsV7(input.Id)) throw Invalid("id");
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) throw Invalid("reason");
        await Lock();
        var periods = db.Set<PeriodChange>();
        var prior = await periods.SingleOrDefaultAsync(x => x.Id == input.Id, Ct);
        if (prior != null)
        {
            if (prior.Month != first || prior.Closed != close || prior.Reason != reason ||
                prior.ActorId != db.Scope.ActorId || prior.Revision - 1 != input.ExpectedRevision)
                throw Problem(409, "operation_conflict");
            return Results.Ok(PeriodView(prior));
        }
        var last = await periods.Where(x => x.Month == first).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(Ct);
        // Reject stale decisions even if the period has since returned to the state seen by the operator.
        if ((last?.Revision ?? 0) != input.ExpectedRevision || (last?.Closed ?? false) == close)
            throw Problem(409, "period_conflict");
        var next = new PeriodChange(Tenant, Company, input.Id, first, input.ExpectedRevision + 1,
            close, reason, db.Scope.ActorId, DateTime.UtcNow);
        db.Add(next);
        return Results.Ok(PeriodView(next));
    }
}
