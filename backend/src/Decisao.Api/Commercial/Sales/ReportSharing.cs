using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record ShareInput(Guid Id, Guid ReportId, int Revision, string Audience);

internal sealed partial class SalesReportService
{
    /// <summary>Requires ownership across the tenant before cross-company publication.</summary>
    private Task<bool> TenantPublisher() => db.Database.SqlQuery<bool>(
        $"SELECT reporting.owns_all_companies({db.Scope.ActorId}) AS \"Value\"").SingleAsync(Ct);

    /// <summary>Shares a report definition without transferring the author's data permissions.</summary>
    internal async Task<IResult> PublishReport(ShareInput input)
    {
        Require("reports.sales");
        if (input.Audience is not ("company" or "tenant")) throw Invalid("audience");
        if (input.Id == Guid.Empty) throw Invalid("id");
        var tenantWide = input.Audience == "tenant";
        if (tenantWide && !await TenantPublisher()) throw Problem(403, "forbidden");
        var version = await db.Set<ReportVersion>().SingleOrDefaultAsync(
            v => v.ReportId == input.ReportId && v.Revision == input.Revision, Ct);
        if (version == null) throw Problem(404, "not_found");
        if (version.Columns.Intersect(CostMetrics.Select(m => m.Key)).Any()) Require("products.view_cost");
        if (version.StoreId is Guid store && (tenantWide || !await stores.AnyAsync(s => s.Id == store, Ct)))
            throw Invalid("storeId");

        var owner = db.Scope.ActorId;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner.ToString()}, 109))", Ct);
        var shares = db.Set<ReportShare>();
        var old = await shares.SingleOrDefaultAsync(s => s.Id == input.Id, Ct);
        if (old != null)
        {
            if (old.ReportId != version.ReportId || old.Revision != version.Revision || old.TenantWide != tenantWide ||
                old.RevokedAt != null) throw Conflict("report_share_conflict");
            return Results.NoContent();
        }
        if (await shares.AnyAsync(s => s.ReportId == version.ReportId && s.Revision == version.Revision && s.RevokedAt == null, Ct))
            throw Conflict("report_share_conflict");
        shares.Add(new ReportShare(Tenant, Company, owner, version.ReportId, version.Revision, input.Id, tenantWide, DateTime.UtcNow));
        return Results.NoContent();
    }

    /// <summary>Withdraws access to a published report definition.</summary>
    internal async Task<IResult> RevokeReport(Guid id)
    {
        Require("reports.sales");
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({db.Scope.ActorId.ToString()}, 109))", Ct);
        var share = await db.Set<ReportShare>().SingleOrDefaultAsync(s => s.Id == id, Ct);
        if (share == null) throw Problem(404, "not_found");
        share.RevokedAt ??= DateTime.UtcNow;
        return Results.NoContent();
    }

    private sealed record SharedSales(Guid Id, int Revision, string Name, string[] Columns, string GroupBy,
        DateOnly DateFrom, DateOnly DateTo, Guid? StoreId, DateTime PublishedAt, bool TenantWide);

    /// <summary>Lists definitions shared with the current reader.</summary>
    internal async Task<IResult> SharedReports()
    {
        Require("reports.sales");
        http.Response.Headers.CacheControl = "no-store";
        if (!int.TryParse(Query("page") ?? "1", out var page) || page is < 1 or > 1000000)
            throw Invalid("page");
        // Only published definitions cross the private EF scope. RLS checks the author's
        // ownership again, and all data queries still run in the reader's company.
        var available = db.Database.SqlQuery<SharedSales>($"""
            SELECT s.id AS "Id", v.revision AS "Revision", v.name AS "Name", v.columns AS "Columns",
                v.group_by AS "GroupBy", v.date_from AS "DateFrom", v.date_to AS "DateTo",
                v.store_id AS "StoreId", s.published_at AS "PublishedAt", s.tenant_wide AS "TenantWide"
            FROM reporting.report_share s JOIN reporting.report_version v
                USING (tenant_id, company_id, owner_id, report_id, revision)
            WHERE s.tenant_id = {Tenant} AND s.revoked_at IS NULL
                AND (s.company_id <> {Company} OR s.owner_id <> {db.Scope.ActorId})
                AND ((s.company_id = {Company} AND NOT s.tenant_wide)
                    OR (s.tenant_wide AND v.store_id IS NULL AND reporting.owns_all_companies(s.owner_id)))
                AND ({Costs} OR NOT (v.columns && ARRAY['grossProfit','grossMargin']::text[]))
            """).Where(v => v.StoreId == null || stores.Any(store => store.Id == v.StoreId));
        const int size = 25;
        var rows = await available.OrderByDescending(v => v.PublishedAt).ThenBy(v => v.Id)
            .Skip((page - 1) * size).Take(size + 1).ToListAsync(Ct);
        return Results.Ok(new { items = rows.Take(size), hasMore = rows.Count > size });
    }
}
