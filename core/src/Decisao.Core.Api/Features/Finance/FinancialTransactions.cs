using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task<IResult> ListTransactionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);

        var accountId = ParseGuid(ctx.Request.Query["accountId"].FirstOrDefault(), "accountId");
        var direction = ctx.Request.Query["direction"].FirstOrDefault();
        var kind = ctx.Request.Query["kind"].FirstOrDefault();
        var categoryId = ParseGuid(ctx.Request.Query["categoryId"].FirstOrDefault(), "categoryId");
        var dateFrom = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom");
        var dateTo = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo");

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where tenant_id = ").BindTenant(caller);
            if (accountId.HasValue) where.Push(" and account_id = ").Bind(accountId.Value);
            if (!string.IsNullOrEmpty(direction)) where.Push(" and direction = ").Bind(direction);
            if (!string.IsNullOrEmpty(kind)) where.Push(" and kind = ").Bind(kind);
            if (categoryId.HasValue) where.Push(" and category_id = ").Bind(categoryId.Value);
            if (dateFrom.HasValue) where.Push(" and transaction_date >= ").Bind(dateFrom.Value);
            if (dateTo.HasValue) where.Push(" and transaction_date <= ").Bind(dateTo.Value);

            await using var countCmd = new NpgsqlCommand($"select count(*) from financial_transaction {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            await using var sel = new NpgsqlCommand($"""
                select {TransactionSelectCols}
                from financial_transaction {where.Sql}
                order by transaction_date desc, created_at desc, id desc
                offset {paging.Offset} limit {paging.Size}
                """, conn);
            foreach (var p in where.Parameters) sel.Parameters.AddWithValue(p ?? DBNull.Value);

            var list = new List<FinancialTransactionResponse>();
            await using var r = await sel.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) list.Add(ReadTransaction(r));
            return (list.ToArray(), count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetTransactionAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var item = await FindTransactionAsync(db, caller.CompanyId, id, ct);
        return item is null ? throw ProblemException.NotFound() : Results.Ok(item);
    }

    private static async Task<IResult> CreateTransactionAsync(HttpContext ctx, CreateTransactionRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.create", ct);
        if (req.AccountId is null) throw ProblemException.Invalid("accountId", "Informe a conta financeira.");
        if (req.Direction is not (FinanceLedgerService.Credit or FinanceLedgerService.Debit))
            throw ProblemException.Invalid("direction", "Use 'credit' ou 'debit'.");
        if (req.Amount is null || req.Amount <= 0m) throw ProblemException.Invalid("amount", "O valor deve ser maior que zero.");
        if (string.IsNullOrWhiteSpace(req.Description)) throw ProblemException.Invalid("description", "não deve estar em branco");

        Guid id;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            if (req.CategoryId.HasValue)
                await RequireCategoryKindAsync(tx, req.CategoryId.Value, req.Direction == FinanceLedgerService.Credit ? "income" : "expense", "categoryId", ct);

            id = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                AccountId: req.AccountId.Value,
                Direction: req.Direction,
                Amount: req.Amount.Value,
                Kind: "manual",
                Description: req.Description.Trim(),
                TransactionDate: req.TransactionDate ?? TodayLocal(),
                CategoryId: req.CategoryId,
                CostCenterId: req.CostCenterId,
                PartnerId: req.PartnerId), ct);
            await tx.CommitAsync(ct);
        }

        var created = await FindTransactionAsync(db, caller.CompanyId, id, ct);
        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/financial-transactions/{id}";
        ctx.Response.Headers.Location = location;
        return Results.Json(created!, AppJsonContext.Default.FinancialTransactionResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<FinancialTransactionResponse?> FindTransactionAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand($"select {TransactionSelectCols} from financial_transaction where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadTransaction(r) : null;
        }, ct);

    internal static FinancialTransactionResponse ReadTransaction(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        AccountId: r.GetGuid(1),
        Direction: r.GetString(2),
        Amount: Money(r.GetDecimal(3)),
        BalanceAfter: Money(r.GetDecimal(4)),
        TransactionDate: FormatDate(r.GetFieldValue<DateOnly>(5)),
        Description: r.GetString(6),
        Kind: r.GetString(7),
        CategoryId: r.IsDBNull(8) ? null : r.GetGuid(8),
        CostCenterId: r.IsDBNull(9) ? null : r.GetGuid(9),
        PartnerId: r.IsDBNull(10) ? null : r.GetGuid(10),
        InstallmentId: r.IsDBNull(11) ? null : r.GetGuid(11),
        PrincipalAmount: r.IsDBNull(12) ? null : Money(r.GetDecimal(12)),
        InterestAmount: r.IsDBNull(13) ? null : Money(r.GetDecimal(13)),
        FineAmount: r.IsDBNull(14) ? null : Money(r.GetDecimal(14)),
        DiscountAmount: r.IsDBNull(15) ? null : Money(r.GetDecimal(15)),
        TransferId: r.IsDBNull(16) ? null : r.GetGuid(16),
        CashSessionId: r.IsDBNull(17) ? null : r.GetGuid(17),
        ReversalOf: r.IsDBNull(18) ? null : r.GetGuid(18),
        ReversedAt: r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        Reconciled: r.GetBoolean(20),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(21).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        CreatedBy: r.IsDBNull(22) ? null : r.GetGuid(22));
}
