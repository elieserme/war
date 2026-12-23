using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task<IResult> CancelTitleAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.cancel", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var reason = AuthParitySupport.GetOptionalString(body, "reason");
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Trim().Length > 1000)
            throw ProblemException.Invalid("reason", "máximo de 1000 caracteres");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        if (existing.GetString("status") == "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus("cancelled", "cancelar");
        if (existing.GetDecimal("paidAmount") > 0m)
            throw ProblemException.Conflict("title_has_settlements", "O título já tem baixas; estorne os lançamentos antes de cancelar.");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", reason.Trim());
        var instSpec = TitleSpec.Children[0];
        foreach (var row in updated.Children[0])
            row.Set(instSpec, "status", "cancelled");

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> ListInstallmentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);

        var kind = ctx.Request.Query["kind"].FirstOrDefault();
        var status = ctx.Request.Query["status"].FirstOrDefault();
        var sourceType = ctx.Request.Query["sourceType"].FirstOrDefault();
        var sourceId = ParseGuid(ctx.Request.Query["sourceId"].FirstOrDefault(), "sourceId");
        var partnerId = ParseGuid(ctx.Request.Query["partnerId"].FirstOrDefault(), "partnerId");
        var categoryId = ParseGuid(ctx.Request.Query["categoryId"].FirstOrDefault(), "categoryId");
        var dueFrom = ParseDate(ctx.Request.Query["dueFrom"].FirstOrDefault(), "dueFrom");
        var dueTo = ParseDate(ctx.Request.Query["dueTo"].FirstOrDefault(), "dueTo");
        var overdue = string.Equals(ctx.Request.Query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

        var today = TodayLocal();
        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where i.tenant_id = ").BindTenant(caller, "i.");
            if (!string.IsNullOrEmpty(kind)) where.Push(" and t.kind = ").Bind(kind);
            if (!string.IsNullOrEmpty(status)) where.Push(" and i.status = ").Bind(status);
            if (!string.IsNullOrEmpty(sourceType)) where.Push(" and t.source_type = ").Bind(sourceType);
            if (sourceId.HasValue) where.Push(" and t.source_id = ").Bind(sourceId.Value);
            if (partnerId.HasValue) where.Push(" and t.partner_id = ").Bind(partnerId.Value);
            if (categoryId.HasValue) where.Push(" and t.category_id = ").Bind(categoryId.Value);
            if (dueFrom.HasValue) where.Push(" and i.due_date >= ").Bind(dueFrom.Value);
            if (dueTo.HasValue) where.Push(" and i.due_date <= ").Bind(dueTo.Value);
            if (overdue) where.Push(" and i.status in ('open', 'partial') and i.due_date < ").Bind(today);

            await using var countCmd = new NpgsqlCommand($"select count(*) {InstallmentFromSql} {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            await using var sel = new NpgsqlCommand($"""
                select {InstallmentSelectCols}
                {InstallmentFromSql} {where.Sql}
                order by i.due_date asc, i.id asc
                offset {paging.Offset} limit {paging.Size}
                """, conn);
            foreach (var p in where.Parameters) sel.Parameters.AddWithValue(p ?? DBNull.Value);

            var list = new List<FinancialInstallmentResponse>();
            await using var r = await sel.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) list.Add(ReadInstallment(r, today));
            return (list.ToArray(), count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetInstallmentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.read", ct);
        var item = await FindInstallmentAsync(db, caller.CompanyId, id, ct);
        return item is null ? throw ProblemException.NotFound() : Results.Ok(item);
    }

    private static async Task<FinancialInstallmentResponse?> FindInstallmentAsync(DbSession db, string tenantId, Guid id, CancellationToken ct)
    {
        var today = TodayLocal();
        return await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand($"""
                select {InstallmentSelectCols}
                {InstallmentFromSql}
                where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadInstallment(r, today) : null;
        }, ct);
    }

    private static FinancialInstallmentResponse ReadInstallment(NpgsqlDataReader r, DateOnly today)
    {
        var due = r.GetFieldValue<DateOnly>(10);
        var amt = r.GetDecimal(11);
        var paid = r.GetDecimal(12);
        var status = r.GetString(13);
        var overdue = status is ("open" or "partial") && due < today;
        return new FinancialInstallmentResponse(
            Id: r.GetGuid(0),
            TitleId: r.GetGuid(1),
            TitleCode: r.GetString(2),
            Kind: r.GetString(3),
            Description: r.GetString(4),
            PartnerId: r.IsDBNull(5) ? null : r.GetGuid(5),
            PartnerName: r.IsDBNull(6) ? null : r.GetString(6),
            CategoryId: r.GetGuid(7),
            InstallmentNumber: r.GetInt16(8),
            InstallmentsCount: r.GetInt16(9),
            DueDate: FormatDate(due),
            Amount: Money(amt),
            PaidAmount: Money(paid),
            CreditedAmount: Money(r.GetDecimal(18)),
            Remaining: Money(Math.Max(amt - paid - r.GetDecimal(18), 0m)),
            Status: status,
            Overdue: overdue,
            PaidAt: r.IsDBNull(14) ? null : FormatDate(r.GetFieldValue<DateOnly>(14)),
            PaymentMethodId: r.IsDBNull(15) ? null : r.GetGuid(15),
            SourceType: r.GetString(16),
            SourceId: r.IsDBNull(17) ? null : r.GetGuid(17));
    }
}
