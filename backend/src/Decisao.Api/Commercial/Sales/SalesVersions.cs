using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record SalesVersionInput(Guid ReportId, Guid OperationId, int ExpectedRevision, string Name,
    string[] Columns, string GroupBy, DateOnly DateFrom, DateOnly DateTo, Guid? StoreId = null);

internal sealed partial class SalesReportService
{
    /// <summary>Projects an immutable report version for the client.</summary>
    private static object SalesVersionView(ReportVersion version) => new {
        version.ReportId, version.Revision, version.Name, version.Columns, version.GroupBy,
        version.DateFrom, version.DateTo, version.StoreId, version.CreatedAt
    };

    /// <summary>Lists saved sales report definitions available to the author.</summary>
    internal async Task<IResult> SalesVersions()
    {
        Require("reports.sales");
        http.Response.Headers.CacheControl = "no-store";
        if (!int.TryParse(Query("page") ?? "1", out var page) || page is < 1 or > 1000000)
            throw Invalid("page");
        var versions = db.Set<ReportVersion>().AsNoTracking()
            .Where(v => v.StoreId == null || stores.Any(store => store.Id == v.StoreId));
        if (!Costs)
            versions = versions.Where(v => !v.Columns.Contains("grossMargin") && !v.Columns.Contains("grossProfit"));
        const int size = 25;
        var rows = await versions.OrderByDescending(v => v.CreatedAt).ThenBy(v => v.OperationId)
            .Skip((page - 1) * size).Take(size + 1).ToListAsync(Ct);
        var ids = rows.Take(size).Select(v => v.ReportId).ToArray();
        var shares = await db.Set<ReportShare>().Where(s => ids.Contains(s.ReportId) && s.RevokedAt == null)
            .Select(s => new { s.Id, s.ReportId, s.Revision, s.TenantWide }).ToListAsync(Ct);
        var visible = shares.Where(s => rows.Take(size).Any(v => v.ReportId == s.ReportId && v.Revision == s.Revision));
        return Results.Ok(new { items = rows.Take(size).Select(SalesVersionView), hasMore = rows.Count > size,
            tenantPublisher = await TenantPublisher(), shares = visible });
    }

    /// <summary>Appends a report version while recognizing retries of the same save.</summary>
    internal async Task<IResult> SaveSalesVersion(SalesVersionInput input)
    {
        Require("reports.sales");
        http.Response.Headers.CacheControl = "no-store";
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl)) throw Invalid("name");
        if (input.ReportId == Guid.Empty || input.OperationId == Guid.Empty || input.ExpectedRevision is < 0 or int.MaxValue)
            throw Invalid("reportId");
        if (input.DateFrom == default || input.DateFrom > input.DateTo) throw Invalid("dateFrom");
        if (input.GroupBy is not ("day" or "month" or "none")) throw Invalid("groupBy");
        var columns = input.Columns;
        var restricted = CostMetrics.Select(m => m.Key);
        if (columns is not { Length: >= 1 and <= 5 } || columns.Distinct().Count() != columns.Length ||
            columns.Except(BasicMetrics.Select(m => m.Key).Concat(restricted)).Any()) throw Invalid("columns");
        if (columns.Intersect(restricted).Any()) Require("products.view_cost");
        if (input.StoreId is Guid store && !await stores.AnyAsync(s => s.Id == store, Ct)) throw Invalid("storeId");

        // Serialize the owner's revision check with retries, without blocking sales writes.
        var owner = db.Scope.ActorId;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner.ToString()}, 109))", Ct);
        var versions = db.Set<ReportVersion>();
        var prior = await versions.SingleOrDefaultAsync(v => v.OperationId == input.OperationId, Ct);
        if (prior != null)
        {
            if (prior.ReportId != input.ReportId || prior.Revision != input.ExpectedRevision + 1 ||
                prior.Name != name || !prior.Columns.SequenceEqual(columns) || prior.GroupBy != input.GroupBy ||
                prior.DateFrom != input.DateFrom || prior.DateTo != input.DateTo || prior.StoreId != input.StoreId)
                throw Conflict("report_operation_conflict");
            return Results.Ok(SalesVersionView(prior));
        }
        var last = await versions.Where(v => v.ReportId == input.ReportId).MaxAsync(v => (int?)v.Revision, Ct) ?? 0;
        if (last != input.ExpectedRevision) throw Conflict("report_revision_conflict");
        // Match PostgreSQL microseconds in both the first response and retries.
        var now = DateTime.UtcNow;
        var version = new ReportVersion(Tenant, Company, owner, input.ReportId, last + 1, input.OperationId,
            name, columns, input.GroupBy, input.DateFrom, input.DateTo, input.StoreId,
            now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));
        versions.Add(version);
        return Results.Ok(SalesVersionView(version));
    }
}
