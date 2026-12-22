using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Billing;

internal static class MonthlyBilling
{
    /// <summary>Supplies the reference instant for this billing run.</summary>
    internal static Task<DateTime> Now(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    /// <summary>Computes a cycle boundary from the subscription calendar.</summary>
    internal static DateTime Boundary(DateTime anchor, int number)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        return TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.ConvertTimeFromUtc(anchor, zone).AddMonths(number), zone);
    }

    /// <summary>Determines when the subscription stops granting access.</summary>
    internal static DateTime AccessEnd(DateTime anchor, DateTime now)
    {
        if (now < anchor) return anchor;
        var number = Math.Max(0, (now.Year - anchor.Year) * 12 + now.Month - anchor.Month - 1);
        while (Boundary(anchor, number) <= now) number++;
        return Boundary(anchor, number);
    }

    /// <summary>Creates the invoice for a due monthly cycle.</summary>
    internal static bool Issue(AppDbContext db, MonthlyContract contract, int number, DateTime now)
    {
        var start = Boundary(contract.StartsAt, number);
        if (start > now) return false;
        var invoice = new BillingInvoice(contract.TenantId, contract.CompanyId, Ids.New(), contract.Price);
        db.Add(invoice);
        db.Add(new MonthlyPeriod(contract.TenantId, contract.CompanyId, contract.OperationId, number, start,
            Boundary(contract.StartsAt, number + 1), invoice.Id));
        return true;
    }

    /// <summary>Processes due subscription changes within a billing scope.</summary>
    internal static async Task<int> Run(NpgsqlDataSource source, Guid actor, CancellationToken cancellation = default)
    {
        var session = new CompanySession(source);
        await using var command = source.CreateCommand("SELECT tenant_id, company_id FROM saas.monthly_due()");
        var scopes = new List<CompanyScope>();
        await using (var reader = await command.ExecuteReaderAsync(cancellation))
            while (await reader.ReadAsync(cancellation))
                scopes.Add(new CompanyScope(reader.GetGuid(0), reader.GetGuid(1), actor, Ids.New()));
        return await RunScopes(scopes, (scope, token) =>
            session.RunAsync(scope, async (db, ct) => {
                var issued = 0;
                await TenantBilling.Lock(db, ct);
                var contracts = await db.Set<MonthlyContract>().AsNoTracking()
                    .Where(x => x.CompanyId == scope.CompanyId).ToListAsync(ct);
                var now = await Now(db, ct);
                // A payer can have several historical contracts. Keep cycles and cutoffs per operation.
                var periods = await db.Set<MonthlyPeriod>()
                    .GroupBy(x => x.OperationId)
                    .Select(g => new { OperationId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.OperationId, x => x.Count, ct);
                var cancellations = await TenantBilling.PendingCancellations(db)
                    .Where(x => x.CompanyId == scope.CompanyId)
                    .Select(x => new { x.OperationId, x.EndsAt })
                    .ToDictionaryAsync(x => x.OperationId, x => x.EndsAt, ct);
                foreach (var contract in contracts)
                {
                    var number = periods.GetValueOrDefault(contract.OperationId);
                    var cancelled = cancellations.TryGetValue(contract.OperationId, out var stop);
                    while ((!cancelled || Boundary(contract.StartsAt, number) < stop)
                           && Issue(db, contract, number, now))
                    {
                        issued++;
                        number++;
                    }
                }
                return issued;
            }, token), cancellation);
    }

    /// <summary>Visits eligible company scopes and counts completed billing work.</summary>
    internal static async Task<int> RunScopes(IEnumerable<CompanyScope> scopes,
        Func<CompanyScope, CancellationToken, Task<int>> process, CancellationToken cancellation)
    {
        var failed = 0;
        var issued = 0;
        foreach (var scope in scopes)
        {
            cancellation.ThrowIfCancellationRequested();
            try { issued += await process(scope, cancellation); }
            catch (Exception ex) when (ex is NpgsqlException or DbUpdateException or TimeoutException)
            {
                // The failed transaction remains due. Do not log database details or skip later payers.
                failed++;
            }
        }
        cancellation.ThrowIfCancellationRequested();
        if (failed > 0) throw new MonthlyBatchException(failed, issued);
        return issued;
    }
}
