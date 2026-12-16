using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public sealed record SettleInstallmentRequest(
    [property: Required] Guid? AccountId,
    decimal? Amount,
    decimal InterestAmount = 0m,
    decimal FineAmount = 0m,
    decimal DiscountAmount = 0m,
    decimal FeeAmount = 0m,
    DateOnly? PaidAt = null,
    Guid? PaymentMethodId = null,
    string? Notes = null);

public sealed record SettleBatchRequest(
    [property: Required] Guid[] InstallmentIds,
    [property: Required] Guid? AccountId,
    DateOnly? PaidAt = null,
    Guid? PaymentMethodId = null);

public sealed record CreateTransactionRequest(
    [property: Required] Guid? AccountId,
    [property: Required] string Direction,
    [property: Required] decimal? Amount,
    [property: Required, StringLength(255)] string Description,
    DateOnly? TransactionDate = null,
    Guid? CategoryId = null,
    Guid? CostCenterId = null,
    Guid? PartnerId = null);

public sealed record FinancialInstallmentResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("titleId")] Guid TitleId,
    [property: JsonPropertyName("titleCode")] string TitleCode,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("categoryId")] Guid CategoryId,
    [property: JsonPropertyName("installmentNumber")] short InstallmentNumber,
    [property: JsonPropertyName("installmentsCount")] short InstallmentsCount,
    [property: JsonPropertyName("dueDate")] string DueDate,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("paidAmount")] string PaidAmount,
    [property: JsonPropertyName("remainingAmount")] string RemainingAmount,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("paidAt")] string? PaidAt);

public sealed record FinancialTransactionResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("accountId")] Guid AccountId,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("transactionDate")] string TransactionDate,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("categoryId")] Guid? CategoryId,
    [property: JsonPropertyName("costCenterId")] Guid? CostCenterId,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("installmentId")] Guid? InstallmentId,
    [property: JsonPropertyName("transferId")] Guid? TransferId,
    [property: JsonPropertyName("cashSessionId")] Guid? CashSessionId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("reversalOf")] Guid? ReversalOf,
    [property: JsonPropertyName("reversedAt")] string? ReversedAt,
    [property: JsonPropertyName("reconciled")] bool Reconciled,
    [property: JsonPropertyName("balanceAfter")] string BalanceAfter,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public sealed record AccountStatementResponse(
    [property: JsonPropertyName("accountId")] Guid AccountId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("dateFrom")] string DateFrom,
    [property: JsonPropertyName("dateTo")] string DateTo,
    [property: JsonPropertyName("openingBalance")] string OpeningBalance,
    [property: JsonPropertyName("credits")] string Credits,
    [property: JsonPropertyName("debits")] string Debits,
    [property: JsonPropertyName("closingBalance")] string ClosingBalance,
    [property: JsonPropertyName("transactions")] FinancialTransactionResponse[] Transactions);

public sealed record SettleBatchResponse(
    [property: JsonPropertyName("settled")] int Settled,
    [property: JsonPropertyName("totalAmount")] string TotalAmount);

/// <summary>
/// Port of api/internal/finance/finance.go: statements, category tree, titles, installments,
/// settlements, transactions, reversals, and account transfers.
/// </summary>
public static class FinanceEndpoints
{
    public static readonly ResourceSpec TitleSpec = new()
    {
        Entity = "FinancialTitle",
        Table = "financial_title",
        Permission = "financial_titles",
        StoreJsonField = "storeId",
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "receivable|payable"),
            new("partnerId", "partner_id", ColumnKind.Uuid),
            new("description", "description", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("categoryId", "category_id", ColumnKind.Uuid, Required: true),
            new("costCenterId", "cost_center_id", ColumnKind.Uuid),
            new("storeId", "store_id", ColumnKind.Uuid),
            new("issueDate", "issue_date", ColumnKind.Date, DefaultToday: true),
            new("competenceDate", "competence_date", ColumnKind.Date, DefaultToday: true),
            new("totalAmount", "total_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "open"),
            new("documentNumber", "document_number", ColumnKind.Text, MaxLength: 60),
            new("sourceType", "source_type", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "manual"),
            new("sourceId", "source_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
        ],
        Children =
        [
            new("installments", "financial_installment", "title_id", "installment_number, id",
            [
                new("installmentNumber", "installment_number", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)1),
                new("installmentsCount", "installments_count", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)1),
                new("dueDate", "due_date", ColumnKind.Date, Required: true),
                new("amount", "amount", ColumnKind.Decimal, Required: true, DecimalScale: 2, MinValue: 0.01m),
                new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("interestAmount", "interest_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("fineAmount", "fine_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("feeAmount", "fee_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "open"),
                new("paymentMethodId", "payment_method_id", ColumnKind.Uuid),
                new("paidAt", "paid_at", ColumnKind.Date, Mode: FieldMode.ReadOnly),
                new("barCode", "bar_code", ColumnKind.Text, MaxLength: 100),
                new("pixCopyPaste", "pix_copy_paste", ColumnKind.Text, MaxLength: 1000),
            ])
        ],
        SearchJsonFields = ["code", "description", "documentNumber"],
        Hooks = new TitleHooks()
    };

    public static readonly ResourceSpec TransferSpec = new()
    {
        Entity = "FinancialTransfer",
        Table = "financial_transfer",
        Permission = "financial_transfers",
        Fields =
        [
            new("fromAccountId", "from_account_id", ColumnKind.Uuid, Required: true),
            new("toAccountId", "to_account_id", ColumnKind.Uuid, Required: true),
            new("amount", "amount", ColumnKind.Decimal, Required: true, DecimalScale: 2, MinValue: 0.01m),
            new("transferDate", "transfer_date", ColumnKind.Date, DefaultToday: true),
            new("description", "description", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
        ],
        SearchJsonFields = ["description"],
        Hooks = new TransferHooks()
    };

    public static void MapFinanceEndpoints(this IEndpointRouteBuilder routes)
    {
        // Account statement & financial category tree (attached to existing routes from Phase 1)
        routes.MapGet("/v1/financial-accounts/{id:guid}/statement", GetStatementAsync)
            .WithTags("FinancialAccounts")
            .WithSummary("Get account statement with opening/closing balance and transactions");

        routes.MapGet("/v1/financial-categories/tree", GetFinancialCategoryTreeAsync)
            .WithTags("FinancialCategories")
            .WithSummary("Get hierarchical chart of accounts tree");

        // Titles
        routes.MapPost("/v1/financial-titles/{id:guid}/cancel", CancelTitleAsync)
            .WithTags("FinancialTitles")
            .WithSummary("Cancel an unpaid financial title");
        routes.MapCrudResource("/v1/financial-titles", TitleSpec, "FinancialTitles");

        // Installments
        var inst = routes.MapGroup("/v1/financial-installments").WithTags("FinancialInstallments");
        inst.MapGet("", ListInstallmentsAsync).WithSummary("List financial installments with due/overdue filters");
        inst.MapGet("/{id:guid}", GetInstallmentAsync).WithSummary("Get financial installment by id");
        inst.MapPost("/{id:guid}/settle", SettleOneAsync).WithSummary("Settle (pay/receive) an open or partial installment");
        inst.MapPost("/settle-batch", SettleBatchAsync).WithSummary("Settle multiple installments in one transaction");

        // Transactions
        var txGroup = routes.MapGroup("/v1/financial-transactions").WithTags("FinancialTransactions");
        txGroup.MapGet("", ListTransactionsAsync).WithSummary("List financial transactions");
        txGroup.MapPost("", CreateTransactionAsync).WithSummary("Create a manual financial transaction");
        txGroup.MapGet("/{id:guid}", GetTransactionAsync).WithSummary("Get financial transaction by id");
        txGroup.MapPost("/{id:guid}/reverse", ReverseTransactionAsync).WithSummary("Reverse a financial transaction");

        // Transfers
        routes.MapCrudResource("/v1/financial-transfers", TransferSpec, "FinancialTransfers");
    }

    private static async Task<IResult> GetStatementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var to = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo") ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var from = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom") ?? to.AddDays(-29);
        if (from > to)
            throw ProblemException.Invalid("dateFrom", "A data inicial deve ser até a final.");

        var statement = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            string accountName;
            decimal initialOpening;
            await using (var aCmd = new NpgsqlCommand("select name, opening_balance from financial_account where tenant_id = $1 and id = $2", conn))
            {
                aCmd.Parameters.AddWithValue(caller.CompanyId);
                aCmd.Parameters.AddWithValue(id);
                await using var r = await aCmd.ExecuteReaderAsync(token);
                if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
                accountName = r.GetString(0);
                initialOpening = r.GetDecimal(1);
            }

            decimal beforeDelta;
            await using (var bCmd = new NpgsqlCommand("""
                select coalesce(sum(case when direction = 'credit' then amount else -amount end), 0)
                from financial_transaction
                where tenant_id = $1 and account_id = $2 and transaction_date < $3
                """, conn))
            {
                bCmd.Parameters.AddWithValue(caller.CompanyId);
                bCmd.Parameters.AddWithValue(id);
                bCmd.Parameters.AddWithValue(from);
                beforeDelta = (decimal)(await bCmd.ExecuteScalarAsync(token))!;
            }

            var txs = new List<FinancialTransactionResponse>();
            decimal credits = 0m, debits = 0m;
            await using (var tCmd = new NpgsqlCommand("""
                select id, account_id, direction, amount, transaction_date, description, category_id, cost_center_id,
                       partner_id, installment_id, transfer_id, cash_session_id, kind, reversal_of, reversed_at,
                       reconciled, balance_after, created_at
                from financial_transaction
                where tenant_id = $1 and account_id = $2 and transaction_date >= $3 and transaction_date <= $4
                order by transaction_date, id
                """, conn))
            {
                tCmd.Parameters.AddWithValue(caller.CompanyId);
                tCmd.Parameters.AddWithValue(id);
                tCmd.Parameters.AddWithValue(from);
                tCmd.Parameters.AddWithValue(to);
                await using var r = await tCmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                {
                    var item = ReadTransaction(r);
                    var amt = r.GetDecimal(3);
                    if (item.Direction == FinanceLedgerService.Credit) credits += amt;
                    else debits += amt;
                    txs.Add(item);
                }
            }

            var opening = FinanceLedgerService.Scale2(initialOpening + beforeDelta);
            var closing = FinanceLedgerService.Scale2(opening + credits - debits);

            return new AccountStatementResponse(
                id, accountName, FormatDate(from), FormatDate(to),
                Money(opening), Money(credits), Money(debits), Money(closing), [.. txs]);
        }, ct);

        return Results.Ok(statement);
    }

    private static async Task<IResult> GetFinancialCategoryTreeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_categories.read", ct);
        var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cols = "id, " + string.Join(", ", RegistersEndpoints.FinancialCategorySpec.Fields.Select(f => f.SqlColumn));
            await using var cmd = new NpgsqlCommand($"select {cols} from financial_category where tenant_id = $1 order by code, name, id", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            return await GenericCrudEngine.ReadRecordsAsync(cmd, RegistersEndpoints.FinancialCategorySpec, token);
        }, ct);

        var known = records.Select(r => r.Id!.Value).ToHashSet();
        var byParent = new Dictionary<Guid, List<CrudRecord>>();
        var roots = new List<CrudRecord>();
        foreach (var rec in records)
        {
            var p = rec.GetGuid("parentId");
            if (p is null || !known.Contains(p.Value)) roots.Add(rec);
            else
            {
                if (!byParent.TryGetValue(p.Value, out var list)) byParent[p.Value] = list = [];
                list.Add(rec);
            }
        }

        var visited = new HashSet<Guid>();
        JsonArray Build(List<CrudRecord> list)
        {
            var arr = new JsonArray();
            foreach (var r in list)
            {
                var id = r.Id!.Value;
                if (!visited.Add(id)) continue;
                arr.Add((JsonNode)new JsonObject
                {
                    ["data"] = GenericCrudEngine.PresentRecord(caller, r, ctx.RequestServices),
                    ["children"] = byParent.TryGetValue(id, out var sub) ? Build(sub) : new JsonArray()
                });
            }
            return arr;
        }

        return Results.Text(Build(roots).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelTitleAsync(HttpContext ctx, Guid id, ReasonRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.cancel", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        if (existing.GetString("status") == "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus("cancelled", "cancelar");
        if (existing.GetDecimal("paidAmount") > 0m)
            throw ProblemException.Conflict("title_has_payments", "O título já tem baixas; estorne os lançamentos antes de cancelar.");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", req.Reason.Trim());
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
        var partnerId = ParseGuid(ctx.Request.Query["partnerId"].FirstOrDefault(), "partnerId");
        var categoryId = ParseGuid(ctx.Request.Query["categoryId"].FirstOrDefault(), "categoryId");
        var dueFrom = ParseDate(ctx.Request.Query["dueFrom"].FirstOrDefault(), "dueFrom");
        var dueTo = ParseDate(ctx.Request.Query["dueTo"].FirstOrDefault(), "dueTo");
        var overdue = string.Equals(ctx.Request.Query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            const string fromSql = """
                from financial_installment i
                join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
                """;
            var where = new SqlQueryBuilder(" where i.tenant_id = ").Bind(caller.CompanyId);
            if (!string.IsNullOrEmpty(kind)) where.Push(" and t.kind = ").Bind(kind);
            if (!string.IsNullOrEmpty(status)) where.Push(" and i.status = ").Bind(status);
            if (partnerId.HasValue) where.Push(" and t.partner_id = ").Bind(partnerId.Value);
            if (categoryId.HasValue) where.Push(" and t.category_id = ").Bind(categoryId.Value);
            if (dueFrom.HasValue) where.Push(" and i.due_date >= ").Bind(dueFrom.Value);
            if (dueTo.HasValue) where.Push(" and i.due_date <= ").Bind(dueTo.Value);
            if (overdue) where.Push(" and i.status in ('open', 'partial') and i.due_date < ").Bind(DateOnly.FromDateTime(DateTime.UtcNow));

            await using var countCmd = new NpgsqlCommand($"select count(*) {fromSql} {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            await using var sel = new NpgsqlCommand($"""
                select i.id, i.title_id, t.code, t.kind, t.partner_id, t.description, t.category_id,
                       i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount, i.status, i.paid_at
                {fromSql} {where.Sql}
                order by i.due_date asc, i.id asc
                offset {paging.Offset} limit {paging.Size}
                """, conn);
            foreach (var p in where.Parameters) sel.Parameters.AddWithValue(p ?? DBNull.Value);

            var list = new List<FinancialInstallmentResponse>();
            await using var r = await sel.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) list.Add(ReadInstallment(r));
            return (list.ToArray(), count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetInstallmentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.read", ct);
        var item = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select i.id, i.title_id, t.code, t.kind, t.partner_id, t.description, t.category_id,
                       i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount, i.status, i.paid_at
                from financial_installment i
                join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
                where i.tenant_id = $1 and i.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadInstallment(r) : null;
        }, ct);

        return item is null ? throw ProblemException.NotFound() : Results.Ok(item);
    }

    private static async Task<IResult> SettleOneAsync(HttpContext ctx, Guid id, SettleInstallmentRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.settle", ct);
        if (req.AccountId is null) throw ProblemException.Invalid("accountId", "Informe a conta financeira.");

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await SettleInstallmentInTxAsync(tx, id, req.AccountId.Value, req.Amount, req.InterestAmount, req.FineAmount, req.DiscountAmount, req.FeeAmount, req.PaidAt, req.PaymentMethodId, ct);
            await tx.CommitAsync(ct);
        }

        return await GetInstallmentAsync(ctx, id, db, ct);
    }

    private static async Task<IResult> SettleBatchAsync(HttpContext ctx, SettleBatchRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.settle", ct);
        if (req.AccountId is null) throw ProblemException.Invalid("accountId", "Informe a conta financeira.");
        if (req.InstallmentIds is null || req.InstallmentIds.Length == 0)
            throw ProblemException.Invalid("installmentIds", "Informe ao menos uma parcela.");

        var totalSettled = 0m;
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        foreach (var instId in req.InstallmentIds.Distinct())
            totalSettled += await SettleInstallmentInTxAsync(tx, instId, req.AccountId.Value, null, 0m, 0m, 0m, 0m, req.PaidAt, req.PaymentMethodId, ct);

        await tx.CommitAsync(ct);
        return Results.Ok(new SettleBatchResponse(req.InstallmentIds.Distinct().Count(), Money(totalSettled)));
    }

    /// <summary>Settles an installment (Go's finance.Settle); returns the net amount posted.</summary>
    internal static async Task<decimal> SettleInstallmentInTxAsync(
        DbWriteTx tx,
        Guid installmentId,
        Guid accountId,
        decimal? principalOverride,
        decimal interest,
        decimal fine,
        decimal discount,
        decimal fee,
        DateOnly? paidAt,
        Guid? paymentMethodId,
        CancellationToken ct,
        Guid? cashSessionId = null)
    {
        Guid titleId, categoryId;
        Guid? partnerId, costCenterId;
        string kind, titleCode, titleDesc, instStatus;
        decimal instAmount, instPaid;
        short instNumber, instCount;

        await using (var sel = tx.CreateCommand("""
            select i.title_id, t.kind, t.code, t.description, t.category_id, t.cost_center_id, t.partner_id,
                   i.amount, i.paid_amount, i.status, i.installment_number, i.installments_count
            from financial_installment i
            join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
            where i.tenant_id = $1 and i.id = $2
            for update
            """))
        {
            sel.Parameters.AddWithValue(tx.TenantId);
            sel.Parameters.AddWithValue(installmentId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            titleId = r.GetGuid(0);
            kind = r.GetString(1);
            titleCode = r.GetString(2);
            titleDesc = r.GetString(3);
            categoryId = r.GetGuid(4);
            costCenterId = r.IsDBNull(5) ? null : r.GetGuid(5);
            partnerId = r.IsDBNull(6) ? null : r.GetGuid(6);
            instAmount = r.GetDecimal(7);
            instPaid = r.GetDecimal(8);
            instStatus = r.GetString(9);
            instNumber = r.GetInt16(10);
            instCount = r.GetInt16(11);
        }

        if (instStatus is not ("open" or "partial"))
            throw ProblemException.Conflict("invalid_status", "A parcela não está em aberto.");

        var remaining = FinanceLedgerService.Scale2(instAmount - instPaid);
        var principal = FinanceLedgerService.Scale2(principalOverride ?? remaining);
        if (principal <= 0m || principal > remaining)
            throw ProblemException.Invalid("amount", $"O valor deve estar entre 0,01 e {Money(remaining)}.");

        var netCash = FinanceLedgerService.Scale2(principal + interest + fine - discount - fee);
        if (netCash <= 0m)
            throw ProblemException.Invalid("amount", "O valor líquido da baixa deve ser positivo.");

        var settleDate = paidAt ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var direction = kind == "receivable" ? FinanceLedgerService.Credit : FinanceLedgerService.Debit;

        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: accountId,
            Direction: direction,
            Amount: netCash,
            Kind: "settlement",
            Description: $"{titleDesc} ({instNumber}/{instCount})",
            TransactionDate: settleDate,
            CategoryId: categoryId,
            CostCenterId: costCenterId,
            PartnerId: partnerId,
            InstallmentId: installmentId,
            CashSessionId: cashSessionId,
            Principal: principal,
            Interest: interest,
            Fine: fine,
            Discount: discount), ct);

        var nextPaid = FinanceLedgerService.Scale2(instPaid + principal);
        var nextInstStatus = nextPaid >= instAmount ? "paid" : "partial";

        await using (var updInst = tx.CreateCommand("""
            update financial_installment
            set paid_amount = $1, interest_amount = interest_amount + $2, fine_amount = fine_amount + $3,
                discount_amount = discount_amount + $4, fee_amount = fee_amount + $5, status = $6,
                paid_at = $7, payment_method_id = coalesce($8, payment_method_id), updated_at = $9, updated_by = $10
            where tenant_id = $11 and id = $12
            """))
        {
            updInst.Parameters.AddWithValue(nextPaid);
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(interest));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fine));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(discount));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fee));
            updInst.Parameters.AddWithValue(nextInstStatus);
            updInst.Parameters.AddWithValue(settleDate);
            updInst.Parameters.AddWithValue(paymentMethodId.HasValue ? (object)paymentMethodId.Value : DBNull.Value);
            updInst.Parameters.AddWithValue(tx.Now);
            updInst.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            updInst.Parameters.AddWithValue(tx.TenantId);
            updInst.Parameters.AddWithValue(installmentId);
            await updInst.ExecuteNonQueryAsync(ct);
        }

        // Refresh title paid_amount and status
        await using (var updTitle = tx.CreateCommand("""
            update financial_title t
            set paid_amount = sub.paid,
                status = case
                    when sub.paid >= t.total_amount then 'paid'
                    when sub.paid > 0 then 'partial'
                    else 'open'
                end,
                updated_at = $1, updated_by = $2
            from (select coalesce(sum(paid_amount), 0) as paid from financial_installment where tenant_id = $3 and title_id = $4) sub
            where t.tenant_id = $3 and t.id = $4
            """))
        {
            updTitle.Parameters.AddWithValue(tx.Now);
            updTitle.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            updTitle.Parameters.AddWithValue(tx.TenantId);
            updTitle.Parameters.AddWithValue(titleId);
            await updTitle.ExecuteNonQueryAsync(ct);
        }

        return netCash;
    }

    private static async Task<IResult> ListTransactionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);

        var accountId = ParseGuid(ctx.Request.Query["accountId"].FirstOrDefault(), "accountId");
        var direction = ctx.Request.Query["direction"].FirstOrDefault();
        var categoryId = ParseGuid(ctx.Request.Query["categoryId"].FirstOrDefault(), "categoryId");
        var dateFrom = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom");
        var dateTo = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo");

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where tenant_id = ").Bind(caller.CompanyId);
            if (accountId.HasValue) where.Push(" and account_id = ").Bind(accountId.Value);
            if (!string.IsNullOrEmpty(direction)) where.Push(" and direction = ").Bind(direction);
            if (categoryId.HasValue) where.Push(" and category_id = ").Bind(categoryId.Value);
            if (dateFrom.HasValue) where.Push(" and transaction_date >= ").Bind(dateFrom.Value);
            if (dateTo.HasValue) where.Push(" and transaction_date <= ").Bind(dateTo.Value);

            await using var countCmd = new NpgsqlCommand($"select count(*) from financial_transaction {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            await using var sel = new NpgsqlCommand($"""
                select id, account_id, direction, amount, transaction_date, description, category_id, cost_center_id,
                       partner_id, installment_id, transfer_id, cash_session_id, kind, reversal_of, reversed_at,
                       reconciled, balance_after, created_at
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

        Guid id;
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            id = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                AccountId: req.AccountId.Value,
                Direction: req.Direction,
                Amount: req.Amount.Value,
                Kind: "manual",
                Description: req.Description.Trim(),
                TransactionDate: req.TransactionDate,
                CategoryId: req.CategoryId,
                CostCenterId: req.CostCenterId,
                PartnerId: req.PartnerId), ct);
            await tx.CommitAsync(ct);
        }

        var created = await FindTransactionAsync(db, caller.CompanyId, id, ct);
        return Results.Json(created!, AppJsonContext.Default.FinancialTransactionResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ReverseTransactionAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.reverse", ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            Guid accountId;
            string direction, description;
            decimal amount;
            Guid? categoryId, costCenterId, partnerId;
            DateTimeOffset? reversedAt;

            await using (var sel = tx.CreateCommand("""
                select account_id, direction, amount, description, category_id, cost_center_id, partner_id, reversed_at
                from financial_transaction where tenant_id = $1 and id = $2 for update
                """))
            {
                sel.Parameters.AddWithValue(caller.CompanyId);
                sel.Parameters.AddWithValue(id);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
                accountId = r.GetGuid(0);
                direction = r.GetString(1);
                amount = r.GetDecimal(2);
                description = r.GetString(3);
                categoryId = r.IsDBNull(4) ? null : r.GetGuid(4);
                costCenterId = r.IsDBNull(5) ? null : r.GetGuid(5);
                partnerId = r.IsDBNull(6) ? null : r.GetGuid(6);
                reversedAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
            }

            if (reversedAt.HasValue)
                throw ProblemException.Conflict("already_reversed", "Este lançamento já foi estornado.");

            var opposite = direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
            reversalId = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                AccountId: accountId,
                Direction: opposite,
                Amount: amount,
                Kind: "reversal",
                Description: $"Estorno: {description}",
                CategoryId: categoryId,
                CostCenterId: costCenterId,
                PartnerId: partnerId,
                ReversalOf: id), ct);

            await using (var mark = tx.CreateCommand("update financial_transaction set reversed_at = $1 where tenant_id = $2 and id = $3"))
            {
                mark.Parameters.AddWithValue(tx.Now);
                mark.Parameters.AddWithValue(caller.CompanyId);
                mark.Parameters.AddWithValue(id);
                await mark.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        var rev = await FindTransactionAsync(db, caller.CompanyId, reversalId, ct);
        return Results.Ok(rev);
    }

    private static async Task<FinancialTransactionResponse?> FindTransactionAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, account_id, direction, amount, transaction_date, description, category_id, cost_center_id,
                       partner_id, installment_id, transfer_id, cash_session_id, kind, reversal_of, reversed_at,
                       reconciled, balance_after, created_at
                from financial_transaction where tenant_id = $1 and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadTransaction(r) : null;
        }, ct);

    private static FinancialInstallmentResponse ReadInstallment(NpgsqlDataReader r)
    {
        var amt = r.GetDecimal(10);
        var paid = r.GetDecimal(11);
        return new FinancialInstallmentResponse(
            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetGuid(4), r.GetString(5), r.GetGuid(6),
            r.GetInt16(7), r.GetInt16(8), FormatDate(r.GetFieldValue<DateOnly>(9)),
            Money(amt), Money(paid), Money(Math.Max(amt - paid, 0m)),
            r.GetString(12), r.IsDBNull(13) ? null : FormatDate(r.GetFieldValue<DateOnly>(13)));
    }

    private static FinancialTransactionResponse ReadTransaction(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), Money(r.GetDecimal(3)),
        FormatDate(r.GetFieldValue<DateOnly>(4)), r.GetString(5),
        r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetGuid(7),
        r.IsDBNull(8) ? null : r.GetGuid(8), r.IsDBNull(9) ? null : r.GetGuid(9),
        r.IsDBNull(10) ? null : r.GetGuid(10), r.IsDBNull(11) ? null : r.GetGuid(11),
        r.GetString(12), r.IsDBNull(13) ? null : r.GetGuid(13),
        r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        r.GetBoolean(15), Money(r.GetDecimal(16)),
        r.GetFieldValue<DateTimeOffset>(17).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));

    private static Guid? ParseGuid(string? raw, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id)) throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return id;
    }

    private static DateOnly? ParseDate(string? raw, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return d;
    }

    private static string FormatDate(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Money(decimal v) => FinanceLedgerService.Scale2(v).ToString("0.00", CultureInfo.InvariantCulture);

    private sealed class TitleHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                if (existing.GetDecimal("paidAmount") > 0m || existing.GetString("status") == "cancelled")
                    throw ProblemException.Conflict("invalid_status", "Um título com baixas ou cancelado não pode ser editado.");
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("financial_title", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("sourceType", "manual");
            }

            if (record.Children[0].Count == 0)
                throw ProblemException.Invalid("installments", "Informe ao menos uma parcela.");

            var instSpec = TitleSpec.Children[0];
            var count = (short)record.Children[0].Count;
            var total = 0m;
            for (short i = 0; i < count; i++)
            {
                var row = record.Children[0][i];
                row.Set(instSpec, "installmentNumber", (short)(i + 1));
                row.Set(instSpec, "installmentsCount", count);
                total += (decimal)row.Get(instSpec, "amount")!;
            }
            record.Set("totalAmount", FinanceLedgerService.Scale2(total));
        }
    }

    private sealed class TransferHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
                throw ProblemException.Conflict("immutable", "Transferências financeiras não podem ser editadas após criadas.");

            var fromId = record.GetGuid("fromAccountId");
            var toId = record.GetGuid("toAccountId");
            if (fromId == toId)
                throw ProblemException.Invalid("toAccountId", "A conta de destino deve ser diferente da origem.");
            if (fromId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.FinancialAccountSpec, fromId.Value, ct))
                throw ProblemException.Invalid("fromAccountId", "Conta de origem não encontrada.");
            if (toId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.FinancialAccountSpec, toId.Value, ct))
                throw ProblemException.Invalid("toAccountId", "Conta de destino não encontrada.");
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var fromId = record.GetGuid("fromAccountId")!.Value;
            var toId = record.GetGuid("toAccountId")!.Value;
            var amount = record.GetDecimal("amount");
            var date = record.Get("transferDate") as DateOnly? ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var desc = record.GetString("description") ?? "Transferência entre contas";

            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                fromId, FinanceLedgerService.Debit, amount, "transfer_out", desc, date, TransferId: record.Id), ct);
            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                toId, FinanceLedgerService.Credit, amount, "transfer_in", desc, date, TransferId: record.Id), ct);
        }
    }
}
