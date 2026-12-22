using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Auth;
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
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("partnerName")] string? PartnerName,
    [property: JsonPropertyName("categoryId")] Guid CategoryId,
    [property: JsonPropertyName("installmentNumber")] short InstallmentNumber,
    [property: JsonPropertyName("installmentsCount")] short InstallmentsCount,
    [property: JsonPropertyName("dueDate")] string DueDate,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("paidAmount")] string PaidAmount,
    [property: JsonPropertyName("remaining")] string Remaining,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("overdue")] bool Overdue,
    [property: JsonPropertyName("paidAt")] string? PaidAt,
    [property: JsonPropertyName("paymentMethodId")] Guid? PaymentMethodId,
    [property: JsonPropertyName("sourceType")] string SourceType,
    [property: JsonPropertyName("sourceId")] Guid? SourceId);

public sealed record FinancialTransactionResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("accountId")] Guid AccountId,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("balanceAfter")] string BalanceAfter,
    [property: JsonPropertyName("transactionDate")] string TransactionDate,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("categoryId")] Guid? CategoryId,
    [property: JsonPropertyName("costCenterId")] Guid? CostCenterId,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("installmentId")] Guid? InstallmentId,
    [property: JsonPropertyName("principalAmount")] string? PrincipalAmount,
    [property: JsonPropertyName("interestAmount")] string? InterestAmount,
    [property: JsonPropertyName("fineAmount")] string? FineAmount,
    [property: JsonPropertyName("discountAmount")] string? DiscountAmount,
    [property: JsonPropertyName("transferId")] Guid? TransferId,
    [property: JsonPropertyName("cashSessionId")] Guid? CashSessionId,
    [property: JsonPropertyName("reversalOf")] Guid? ReversalOf,
    [property: JsonPropertyName("reversedAt")] string? ReversedAt,
    [property: JsonPropertyName("reconciled")] bool Reconciled,
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("createdBy")] Guid? CreatedBy);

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
/// Port of api/internal/finance/finance.go: statements, category tree, titles (with recurrence),
/// installments, settlements, transactions, reversals, and account transfers.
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
            new("competenceDate", "competence_date", ColumnKind.Date),
            new("totalAmount", "total_amount", ColumnKind.Decimal, Required: true, DecimalScale: 2, MinValue: 0.01m),
            new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "open"),
            new("documentNumber", "document_number", ColumnKind.Text, MaxLength: 60),
            new("sourceType", "source_type", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "manual"),
            new("sourceId", "source_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("recurrence", "recurrence", ColumnKind.Json, Mode: FieldMode.ReadOnly),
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
        ExtraFilterParams = new HashSet<string>(StringComparer.Ordinal) { "dueFrom", "dueTo", "overdue" },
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
            new("description", "description", ColumnKind.Text, MaxLength: 255),
        ],
        SearchJsonFields = ["description"],
        Hooks = new TransferHooks()
    };

    internal const string TransactionSelectCols = """
        id, account_id, direction, amount, balance_after, transaction_date, description, kind,
        category_id, cost_center_id, partner_id, installment_id, principal_amount, interest_amount,
        fine_amount, discount_amount, transfer_id, cash_session_id, reversal_of, reversed_at,
        reconciled, created_at, created_by
        """;

    private const string InstallmentSelectCols = """
        i.id, i.title_id, t.code, t.kind, t.description, t.partner_id, p.name, t.category_id,
        i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount,
        i.status, i.paid_at, i.payment_method_id, t.source_type, t.source_id
        """;

    private const string InstallmentFromSql = """
        from active_financial_installment i
        join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
        left join active_partner p on p.company_uuid = t.company_uuid and p.id = t.partner_id
        """;

    private static DateOnly TodayLocal() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    public static void MapFinanceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/financial-accounts/{id:guid}/statement", GetStatementAsync)
            .WithTags("FinancialAccounts")
            .WithSummary("Get account statement with opening/closing balance and transactions");

        routes.MapGet("/v1/financial-categories/tree", GetFinancialCategoryTreeAsync)
            .WithTags("FinancialCategories")
            .WithSummary("Get hierarchical chart of accounts tree");

        routes.MapPost("/v1/financial-titles/{id:guid}/cancel", CancelTitleAsync)
            .WithTags("FinancialTitles")
            .WithSummary("Cancel an unpaid financial title");
        routes.MapCrudResource("/v1/financial-titles", TitleSpec, "FinancialTitles");

        var inst = routes.MapGroup("/v1/financial-installments").WithTags("FinancialInstallments");
        inst.MapGet("", ListInstallmentsAsync).WithSummary("List financial installments with due/overdue filters");
        inst.MapGet("/{id:guid}", GetInstallmentAsync).WithSummary("Get financial installment by id");
        inst.MapPost("/{id:guid}/settle", SettleOneAsync).WithSummary("Settle (pay/receive) an open or partial installment");
        inst.MapPost("/settle-batch", SettleBatchAsync).WithSummary("Settle multiple installments in one transaction");

        var txGroup = routes.MapGroup("/v1/financial-transactions").WithTags("FinancialTransactions");
        txGroup.MapGet("", ListTransactionsAsync).WithSummary("List financial transactions");
        txGroup.MapPost("", CreateTransactionAsync).WithSummary("Create a manual financial transaction");
        txGroup.MapGet("/{id:guid}", GetTransactionAsync).WithSummary("Get financial transaction by id");
        txGroup.MapPost("/{id:guid}/reverse", ReverseTransactionAsync).WithSummary("Reverse a financial transaction");

        routes.MapCrudResource("/v1/financial-transfers", TransferSpec, "FinancialTransfers");
    }

    private static async Task<IResult> GetStatementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var to = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo") ?? TodayLocal();
        var from = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom") ?? to.AddDays(-29);
        if (from > to)
            throw ProblemException.Invalid("dateFrom", "A data inicial deve ser até a final.");

        var statement = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            string accountName;
            decimal initialOpening;
            await using (var aCmd = new NpgsqlCommand("select name, opening_balance from active_financial_account where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn))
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
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and account_id = $2 and transaction_date < $3
                """, conn))
            {
                bCmd.Parameters.AddWithValue(caller.CompanyId);
                bCmd.Parameters.AddWithValue(id);
                bCmd.Parameters.AddWithValue(from);
                beforeDelta = (decimal)(await bCmd.ExecuteScalarAsync(token))!;
            }

            var txs = new List<FinancialTransactionResponse>();
            decimal credits = 0m, debits = 0m;
            await using (var tCmd = new NpgsqlCommand($"""
                select {TransactionSelectCols}
                from financial_transaction
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and account_id = $2 and transaction_date >= $3 and transaction_date <= $4
                order by transaction_date, created_at, id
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
            await using var cmd = new NpgsqlCommand($"select {cols} from active_financial_category where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) order by code, name, id", conn);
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

    private static async Task<IResult> SettleOneAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.settle", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);

        var accountId = AuthParitySupport.GetOptionalGuid(body, "accountId")
            ?? throw ProblemException.Invalid("accountId", "Informe a conta financeira.");
        var amount = AuthParitySupport.GetOptionalDecimal(body, "amount");
        var interest = AuthParitySupport.GetOptionalDecimal(body, "interest") ?? AuthParitySupport.GetOptionalDecimal(body, "interestAmount") ?? 0m;
        var fine = AuthParitySupport.GetOptionalDecimal(body, "fine") ?? AuthParitySupport.GetOptionalDecimal(body, "fineAmount") ?? 0m;
        var discount = AuthParitySupport.GetOptionalDecimal(body, "discount") ?? AuthParitySupport.GetOptionalDecimal(body, "discountAmount") ?? 0m;
        var fee = AuthParitySupport.GetOptionalDecimal(body, "fee") ?? AuthParitySupport.GetOptionalDecimal(body, "feeAmount") ?? 0m;
        var paymentMethodId = AuthParitySupport.GetOptionalGuid(body, "paymentMethodId");
        var paidAtStr = AuthParitySupport.GetOptionalString(body, "paidAt");
        DateOnly? paidAt = null;
        if (!string.IsNullOrWhiteSpace(paidAtStr))
        {
            if (!DateOnly.TryParseExact(paidAtStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'paidAt' deve ser uma data (aaaa-mm-dd).");
            paidAt = d;
        }

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var touchedTitles = new Dictionary<Guid, CrudRecord>();
            await SettleInstallmentInTxAsync(tx, id, accountId, amount, interest, fine, discount, fee, paidAt, paymentMethodId, string.Empty, touchedTitles, ct);
            await AuditTouchedTitlesAsync(tx, touchedTitles, ct);
            await tx.CommitAsync(ct);
        }

        return await GetInstallmentAsync(ctx, id, db, ct);
    }

    private static async Task<IResult> SettleBatchAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.settle", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);

        var accountId = AuthParitySupport.GetOptionalGuid(body, "accountId")
            ?? throw ProblemException.Invalid("accountId", "Informe a conta financeira.");
        var paymentMethodId = AuthParitySupport.GetOptionalGuid(body, "paymentMethodId");
        var paidAtStr = AuthParitySupport.GetOptionalString(body, "paidAt");
        DateOnly? paidAt = null;
        if (!string.IsNullOrWhiteSpace(paidAtStr))
        {
            if (!DateOnly.TryParseExact(paidAtStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'paidAt' deve ser uma data (aaaa-mm-dd).");
            paidAt = d;
        }

        var itemsList = new List<(int Index, Guid InstallmentId, decimal? Amount, decimal Interest, decimal Fine, decimal Discount, decimal Fee)>();
        if (body.TryGetPropertyValue("items", out var itemsNode) && itemsNode is JsonArray itemsArr)
        {
            if (itemsArr.Count == 0)
                throw ProblemException.Invalid("items", "Informe ao menos uma parcela.");
            for (var i = 0; i < itemsArr.Count; i++)
            {
                if (itemsArr[i] is not JsonObject itemObj)
                    throw ProblemException.Invalid($"items[{i}]", "Item inválido.");
                var iid = AuthParitySupport.GetOptionalGuid(itemObj, "installmentId")
                    ?? throw ProblemException.Invalid($"items[{i}].installmentId", "não deve ser nulo");
                var amt = AuthParitySupport.GetOptionalDecimal(itemObj, "amount");
                var interest = AuthParitySupport.GetOptionalDecimal(itemObj, "interest") ?? AuthParitySupport.GetOptionalDecimal(itemObj, "interestAmount") ?? 0m;
                var fine = AuthParitySupport.GetOptionalDecimal(itemObj, "fine") ?? AuthParitySupport.GetOptionalDecimal(itemObj, "fineAmount") ?? 0m;
                var discount = AuthParitySupport.GetOptionalDecimal(itemObj, "discount") ?? AuthParitySupport.GetOptionalDecimal(itemObj, "discountAmount") ?? 0m;
                var fee = AuthParitySupport.GetOptionalDecimal(itemObj, "fee") ?? AuthParitySupport.GetOptionalDecimal(itemObj, "feeAmount") ?? 0m;
                itemsList.Add((i, iid, amt, interest, fine, discount, fee));
            }
        }
        else if (body.TryGetPropertyValue("installmentIds", out var idsNode) && idsNode is JsonArray idsArr && idsArr.Count > 0)
        {
            for (var i = 0; i < idsArr.Count; i++)
            {
                if (idsArr[i] is not JsonValue iv || !iv.TryGetValue<string>(out var s) || !Guid.TryParse(s, out var g))
                    throw ProblemException.Invalid($"installmentIds[{i}]", "UUID inválido.");
                itemsList.Add((i, g, null, 0m, 0m, 0m, 0m));
            }
        }
        else
        {
            throw ProblemException.Invalid("items", "Informe ao menos uma parcela.");
        }

        var settledIds = new List<Guid>(itemsList.Count);
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var touchedTitles = new Dictionary<Guid, CrudRecord>();
            foreach (var it in itemsList)
            {
                await SettleInstallmentInTxAsync(
                    tx, it.InstallmentId, accountId, it.Amount, it.Interest, it.Fine, it.Discount, it.Fee,
                    paidAt, paymentMethodId, $"items[{it.Index}].", touchedTitles, ct);
                settledIds.Add(it.InstallmentId);
            }
            await AuditTouchedTitlesAsync(tx, touchedTitles, ct);
            await tx.CommitAsync(ct);
        }

        var today = TodayLocal();
        var views = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand($"""
                select {InstallmentSelectCols}
                {InstallmentFromSql}
                where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.id = any($2)
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(settledIds.ToArray());
            var map = new Dictionary<Guid, FinancialInstallmentResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                var v = ReadInstallment(r, today);
                map[v.Id] = v;
            }
            return settledIds.Where(map.ContainsKey).Select(id => map[id]).ToArray();
        }, ct);

        return Results.Ok(views);
    }

    private static async Task AuditTouchedTitlesAsync(DbWriteTx tx, Dictionary<Guid, CrudRecord> beforeByTitle, CancellationToken ct)
    {
        foreach (var (titleId, before) in beforeByTitle)
        {
            var after = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, false, ct);
            if (after is null) continue;
            var beforeJson = GenericCrudEngine.BuildSnapshotJson(before);
            var afterJson = GenericCrudEngine.BuildSnapshotJson(after);
            if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
                await tx.AuditAsync("FinancialTitle", titleId, AuditRevType.Update, afterJson, ct);
        }
    }

    private static async Task<decimal> SettleInstallmentInTxAsync(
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
        string fieldPrefix,
        Dictionary<Guid, CrudRecord> touchedTitles,
        CancellationToken ct)
    {
        Guid titleId, categoryId;
        Guid? partnerId, costCenterId;
        string kind, titleCode, titleDesc, titleStatus, instStatus;
        short instNum, instCount;
        decimal instAmount, instPaid;

        await using (var sel = tx.CreateCommand("""
            select i.title_id, t.kind, t.code, t.description, t.category_id, t.cost_center_id, t.partner_id,
                   t.status, i.amount, i.paid_amount, i.status, i.installment_number, i.installments_count
            from active_financial_installment i
            join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.id = $2
            for update
            """))
        {
            sel.Parameters.AddWithValue(tx.TenantId);
            sel.Parameters.AddWithValue(installmentId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                if (fieldPrefix.Length > 0)
                    throw ProblemException.Invalid(fieldPrefix + "installmentId", "Parcela não encontrada.");
                throw ProblemException.NotFound();
            }
            titleId = r.GetGuid(0);
            kind = r.GetString(1);
            titleCode = r.GetString(2);
            titleDesc = r.GetString(3);
            categoryId = r.GetGuid(4);
            costCenterId = r.IsDBNull(5) ? null : r.GetGuid(5);
            partnerId = r.IsDBNull(6) ? null : r.GetGuid(6);
            titleStatus = r.GetString(7);
            instAmount = r.GetDecimal(8);
            instPaid = r.GetDecimal(9);
            instStatus = r.GetString(10);
            instNum = r.GetInt16(11);
            instCount = r.GetInt16(12);
        }

        if (!touchedTitles.ContainsKey(titleId))
        {
            var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, false, ct);
            if (before is not null) touchedTitles[titleId] = before;
        }

        if (titleStatus == "cancelled" || instStatus == "cancelled")
            throw ProblemException.Conflict("invalid_status", $"O título {titleCode} está cancelado.");
        if (instStatus is not ("open" or "partial"))
            throw ProblemException.Conflict("invalid_status", "A parcela já está paga.");

        var remaining = FinanceLedgerService.Scale2(instAmount - instPaid);
        var principal = FinanceLedgerService.Scale2(principalOverride ?? remaining);
        if (principal <= 0m || principal > remaining)
            throw ProblemException.Invalid(fieldPrefix + "amount", $"O valor deve ser maior que zero e até {Plain(remaining)}.");

        var netCash = FinanceLedgerService.Scale2(principal + interest + fine - discount - fee);
        if (netCash <= 0m)
            throw ProblemException.Invalid(fieldPrefix + "discount", "O desconto deve ser menor que o valor da baixa.");

        var today = TodayLocal();
        var settleDate = paidAt ?? today;
        if (settleDate > today)
            throw ProblemException.Invalid(fieldPrefix + "paidAt", "A data da baixa não pode ser futura.");

        var direction = kind == "receivable" ? FinanceLedgerService.Credit : FinanceLedgerService.Debit;

        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: accountId,
            Direction: direction,
            Amount: netCash,
            Kind: "settlement",
            Description: $"{titleDesc} ({instNum}/{instCount})",
            TransactionDate: settleDate,
            CategoryId: categoryId,
            CostCenterId: costCenterId,
            PartnerId: partnerId,
            InstallmentId: installmentId,
            PrincipalAmount: principal,
            InterestAmount: interest,
            FineAmount: fine,
            DiscountAmount: discount), ct);

        var nextPaid = FinanceLedgerService.Scale2(instPaid + principal);
        var nextInstStatus = nextPaid >= instAmount ? "paid" : "partial";

        await using (var updInst = tx.CreateCommand("""
            update active_financial_installment
            set paid_amount = $1, interest_amount = interest_amount + $2, fine_amount = fine_amount + $3,
                discount_amount = discount_amount + $4, fee_amount = fee_amount + $5, status = $6,
                paid_at = $7, payment_method_id = coalesce($8, payment_method_id), updated_at = $9, updated_by = $10
            where tenant_id = public.core_tenant($11) and company_uuid = public.core_company($11) and id = $12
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

        await RefreshTitleStatusAsync(tx, titleId, ct);
        return netCash;
    }

    private static async Task RefreshTitleStatusAsync(DbWriteTx tx, Guid titleId, CancellationToken ct)
    {
        await using var updTitle = tx.CreateCommand("""
            update active_financial_title t
            set paid_amount = sub.paid,
                status = case
                    when t.status = 'cancelled' then 'cancelled'
                    when sub.all_paid then 'paid'
                    when sub.paid > 0 then 'partial'
                    else 'open'
                end,
                updated_at = $1, updated_by = $2
            from (
                select coalesce(sum(paid_amount), 0) as paid,
                       bool_and(status = 'paid') as all_paid
                from active_financial_installment
                where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and title_id = $4
            ) sub
            where t.tenant_id = public.core_tenant($3) and t.company_uuid = public.core_company($3) and t.id = $4
            """);
        updTitle.Parameters.AddWithValue(tx.Now);
        updTitle.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        updTitle.Parameters.AddWithValue(tx.TenantId);
        updTitle.Parameters.AddWithValue(titleId);
        await updTitle.ExecuteNonQueryAsync(ct);
    }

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

    private static async Task<IResult> ReverseTransactionAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.reverse", ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            Guid accountId;
            string direction, description, kind;
            decimal amount;
            Guid? categoryId, costCenterId, partnerId, installmentId, transferId, cashSessionId;
            decimal? principal, interest, fine, discount;
            DateTimeOffset? reversedAt;

            await using (var sel = tx.CreateCommand("""
                select account_id, direction, amount, description, kind, category_id, cost_center_id, partner_id,
                       installment_id, transfer_id, cash_session_id, principal_amount, interest_amount, fine_amount,
                       discount_amount, reversed_at
                from financial_transaction where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 for update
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
                kind = r.GetString(4);
                categoryId = r.IsDBNull(5) ? null : r.GetGuid(5);
                costCenterId = r.IsDBNull(6) ? null : r.GetGuid(6);
                partnerId = r.IsDBNull(7) ? null : r.GetGuid(7);
                installmentId = r.IsDBNull(8) ? null : r.GetGuid(8);
                transferId = r.IsDBNull(9) ? null : r.GetGuid(9);
                cashSessionId = r.IsDBNull(10) ? null : r.GetGuid(10);
                principal = r.IsDBNull(11) ? null : r.GetDecimal(11);
                interest = r.IsDBNull(12) ? null : r.GetDecimal(12);
                fine = r.IsDBNull(13) ? null : r.GetDecimal(13);
                discount = r.IsDBNull(14) ? null : r.GetDecimal(14);
                reversedAt = r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15);
            }

            if (kind is "reversal" or "transfer")
                throw ProblemException.Conflict("not_reversible", kind == "transfer" ? "Estorne a transferência excluindo-a." : "Um estorno não é estornado.");
            if (reversedAt.HasValue)
                throw ProblemException.Conflict("already_reversed", "Este lançamento já foi estornado.");

            var opposite = direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
            reversalId = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                AccountId: accountId,
                Direction: opposite,
                Amount: amount,
                Kind: "reversal",
                Description: $"Estorno: {description}",
                TransactionDate: TodayLocal(),
                CategoryId: categoryId,
                CostCenterId: costCenterId,
                PartnerId: partnerId,
                InstallmentId: installmentId,
                TransferId: transferId,
                CashSessionId: cashSessionId,
                ReversalOf: id), ct);

            await using (var mark = tx.CreateCommand("update financial_transaction set reversed_at = $1 where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and id = $3"))
            {
                mark.Parameters.AddWithValue(tx.Now);
                mark.Parameters.AddWithValue(caller.CompanyId);
                mark.Parameters.AddWithValue(id);
                await mark.ExecuteNonQueryAsync(ct);
            }

            if (kind == "settlement" && installmentId.HasValue)
            {
                Guid? titleId = null;
                await using (var tidCmd = tx.CreateCommand("select title_id from active_financial_installment where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 for update"))
                {
                    tidCmd.Parameters.AddWithValue(caller.CompanyId);
                    tidCmd.Parameters.AddWithValue(installmentId.Value);
                    if (await tidCmd.ExecuteScalarAsync(ct) is Guid g) titleId = g;
                }

                if (titleId.HasValue)
                {
                    var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, titleId.Value, true, ct);
                    await using (var updInst = tx.CreateCommand("""
                        update active_financial_installment
                        set paid_amount = greatest(paid_amount - $1, 0),
                            interest_amount = greatest(interest_amount - $2, 0),
                            fine_amount = greatest(fine_amount - $3, 0),
                            discount_amount = greatest(discount_amount - $4, 0),
                            status = case
                                when status = 'cancelled' then 'cancelled'
                                when greatest(paid_amount - $1, 0) = 0 then 'open'
                                else 'partial'
                            end,
                            paid_at = case when greatest(paid_amount - $1, 0) = 0 then null else paid_at end,
                            updated_at = $5, updated_by = $6
                        where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and id = $8
                        """))
                    {
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(principal ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(interest ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fine ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(discount ?? 0m));
                        updInst.Parameters.AddWithValue(tx.Now);
                        updInst.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                        updInst.Parameters.AddWithValue(caller.CompanyId);
                        updInst.Parameters.AddWithValue(installmentId.Value);
                        await updInst.ExecuteNonQueryAsync(ct);
                    }

                    await RefreshTitleStatusAsync(tx, titleId.Value, ct);
                    if (before is not null)
                    {
                        var after = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, titleId.Value, false, ct);
                        if (after is not null)
                            await tx.AuditAsync("FinancialTitle", titleId.Value, AuditRevType.Update, GenericCrudEngine.BuildSnapshotJson(after), ct);
                    }
                }
            }

            await tx.CommitAsync(ct);
        }

        var rev = await FindTransactionAsync(db, caller.CompanyId, reversalId, ct);
        return Results.Ok(rev);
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
            Remaining: Money(Math.Max(amt - paid, 0m)),
            Status: status,
            Overdue: overdue,
            PaidAt: r.IsDBNull(14) ? null : FormatDate(r.GetFieldValue<DateOnly>(14)),
            PaymentMethodId: r.IsDBNull(15) ? null : r.GetGuid(15),
            SourceType: r.GetString(16),
            SourceId: r.IsDBNull(17) ? null : r.GetGuid(17));
    }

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

    private static async Task RequireCategoryKindAsync(DbWriteTx tx, Guid categoryId, string expectedKind, string field, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select kind from active_financial_category where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(categoryId);
        var kind = await cmd.ExecuteScalarAsync(ct) as string;
        if (kind is null)
            throw ProblemException.Invalid(field, "Categoria financeira não encontrada.");
        if (kind != expectedKind)
            throw ProblemException.Invalid(field, expectedKind == "income" ? "Informe uma categoria de receita." : "Informe uma categoria de despesa.");
    }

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
    private static string Plain(decimal v) => v.ToString("0.############################", CultureInfo.InvariantCulture);

    private static DateOnly ShiftDate(DateOnly date, string frequency, int steps) => frequency switch
    {
        "weekly" => date.AddDays(7 * steps),
        "yearly" => date.AddYears(steps),
        _ => date.AddMonths(steps)
    };

    private sealed class TitleHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                if (existing.GetString("sourceType") != "manual")
                    throw ProblemException.Conflict("source_document", $"O título {existing.GetString("code")} é de um documento ({existing.GetString("sourceType")}): mude o documento.");
                if (existing.GetString("status") != "open")
                    throw GenericCrudEngine.InvalidDocumentStatus(existing.GetString("status") ?? string.Empty, "alterar");
                if (existing.GetDecimal("paidAmount") > 0m)
                    throw ProblemException.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.");
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("financial_title", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("sourceType", "manual");
                record.Set("sourceId", null);
                record.Set("cancelledAt", null);
                record.Set("cancelReason", null);

                if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("repeat", out var repNode) && repNode is not null)
                {
                    if (repNode is not JsonObject repObj)
                        throw ProblemException.Invalid("repeat", "Informe a frequência e a quantidade.");
                    var freq = (repObj["frequency"] as JsonValue)?.TryGetValue<string>(out var fs) == true ? fs : string.Empty;
                    if (freq is not ("weekly" or "monthly" or "yearly"))
                        throw ProblemException.Invalid("repeat.frequency", "Use weekly, monthly ou yearly.");
                    if (repObj["count"] is not JsonValue cv || !cv.TryGetValue<decimal>(out var cDec) || cDec != decimal.Truncate(cDec) || cDec < 2m || cDec > 60m)
                        throw ProblemException.Invalid("repeat.count", "Informe de 2 a 60 títulos.");
                    record.Id ??= Guid.CreateVersion7();
                    var recObj = new JsonObject
                    {
                        ["frequency"] = freq,
                        ["count"] = (int)cDec,
                        ["number"] = 1,
                        ["firstTitleId"] = record.Id.Value.ToString()
                    };
                    record.Set("recurrence", recObj.ToJsonString());
                }
            }

            var issueDate = record.Get("issueDate") as DateOnly? ?? TodayLocal();
            record.Set("issueDate", issueDate);
            if (record.Get("competenceDate") is null)
                record.Set("competenceDate", issueDate);

            var kind = record.GetString("kind") ?? "payable";
            var categoryId = record.GetGuid("categoryId")!.Value;
            await RequireCategoryKindAsync(tx, categoryId, kind == "receivable" ? "income" : "expense", "categoryId", ct);

            var partnerId = record.GetGuid("partnerId");
            if (partnerId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, PartnersEndpoints.PartnerSpec, partnerId.Value, ct))
                throw ProblemException.Invalid("partnerId", "Parceiro não encontrado.");
            var ccId = record.GetGuid("costCenterId");
            if (ccId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.CostCenterSpec, ccId.Value, ct))
                throw ProblemException.Invalid("costCenterId", "Centro de custo não encontrado.");
            var storeId = record.GetGuid("storeId");
            if (storeId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId.Value, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var totalAmount = FinanceLedgerService.Scale2(record.GetDecimal("totalAmount"));
            record.Set("totalAmount", totalAmount);
            record.Set("paidAmount", 0m);

            DateOnly firstDue = issueDate;
            if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("firstDueDate", out var fdNode) && fdNode is not null)
            {
                if (fdNode is not JsonValue fdv || !fdv.TryGetValue<string>(out var fdStr) ||
                    !DateOnly.TryParseExact(fdStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out firstDue))
                {
                    throw ProblemException.BadRequest("JSON inválido: o valor de 'firstDueDate' deve ser uma data (aaaa-mm-dd).");
                }
            }

            Guid? termId = null;
            if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("paymentTermId", out var ptNode) && ptNode is not null)
            {
                if (ptNode is not JsonValue ptv || !ptv.TryGetValue<string>(out var ptStr) || !Guid.TryParse(ptStr, out var ptGuid))
                    throw ProblemException.BadRequest("JSON inválido: o valor de 'paymentTermId' deve ser um UUID.");
                termId = ptGuid;
            }

            var instSpec = TitleSpec.Children[0];
            if (termId.HasValue)
            {
                if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, termId.Value, ct))
                    throw ProblemException.Invalid("paymentTermId", "Condição de pagamento não encontrada.");

                var dues = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, termId.Value, firstDue, totalAmount, ct);
                record.Children[0].Clear();
                foreach (var d in dues)
                {
                    var row = new ChildRow(instSpec.Fields.Count);
                    row.Set(instSpec, "dueDate", d.DueDate);
                    row.Set(instSpec, "amount", d.Amount);
                    row.Set(instSpec, "paidAmount", 0m);
                    row.Set(instSpec, "interestAmount", 0m);
                    row.Set(instSpec, "fineAmount", 0m);
                    row.Set(instSpec, "discountAmount", 0m);
                    row.Set(instSpec, "feeAmount", 0m);
                    row.Set(instSpec, "status", "open");
                    record.Children[0].Add(row);
                }
            }
            else if (record.Children[0].Count == 0)
            {
                var row = new ChildRow(instSpec.Fields.Count);
                row.Set(instSpec, "dueDate", firstDue);
                row.Set(instSpec, "amount", totalAmount);
                row.Set(instSpec, "paidAmount", 0m);
                row.Set(instSpec, "interestAmount", 0m);
                row.Set(instSpec, "fineAmount", 0m);
                row.Set(instSpec, "discountAmount", 0m);
                row.Set(instSpec, "feeAmount", 0m);
                row.Set(instSpec, "status", "open");
                record.Children[0].Add(row);
            }
            else
            {
                var sum = record.Children[0].Sum(r => (decimal)r.Get(instSpec, "amount")!);
                if (FinanceLedgerService.Scale2(sum) != totalAmount)
                    throw ProblemException.Invalid("installments", $"A soma das parcelas ({Plain(sum)}) deve ser igual ao total.");

                var sorted = record.Children[0].OrderBy(r => (DateOnly)r.Get(instSpec, "dueDate")!).ToList();
                record.Children[0].Clear();
                record.Children[0].AddRange(sorted);
            }

            var count = (short)record.Children[0].Count;
            for (short i = 0; i < count; i++)
            {
                var row = record.Children[0][i];
                row.Set(instSpec, "installmentNumber", (short)(i + 1));
                row.Set(instSpec, "installmentsCount", count);
                if (row.Get(instSpec, "status") is null) row.Set(instSpec, "status", "open");
                if (row.Get(instSpec, "paidAmount") is null) row.Set(instSpec, "paidAmount", 0m);
                if (row.Get(instSpec, "interestAmount") is null) row.Set(instSpec, "interestAmount", 0m);
                if (row.Get(instSpec, "fineAmount") is null) row.Set(instSpec, "fineAmount", 0m);
                if (row.Get(instSpec, "discountAmount") is null) row.Set(instSpec, "discountAmount", 0m);
                if (row.Get(instSpec, "feeAmount") is null) row.Set(instSpec, "feeAmount", 0m);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var recJson = record.GetString("recurrence");
            if (string.IsNullOrWhiteSpace(recJson)) return;
            var recObj = JsonNode.Parse(recJson) as JsonObject;
            if (recObj is null) return;
            var number = recObj["number"]?.GetValue<int>() ?? 0;
            if (number != 1) return;

            var freq = recObj["frequency"]?.GetValue<string>() ?? "monthly";
            var count = recObj["count"]?.GetValue<int>() ?? 1;
            var firstId = recObj["firstTitleId"]?.GetValue<string>() ?? record.Id!.Value.ToString();
            var instSpec = TitleSpec.Children[0];
            var baseIssue = (DateOnly)record.Get("issueDate")!;
            var baseComp = (DateOnly)record.Get("competenceDate")!;

            for (var n = 1; n < count; n++)
            {
                var (docNum, docCode) = await tx.NextDocumentNumberAsync("financial_title", ct);
                var next = record.Clone();
                next.Id = Guid.CreateVersion7();
                next.Set("number", docNum);
                next.Set("code", docCode);
                next.Set("issueDate", ShiftDate(baseIssue, freq, n));
                next.Set("competenceDate", ShiftDate(baseComp, freq, n));
                next.Set("recurrence", new JsonObject
                {
                    ["frequency"] = freq,
                    ["count"] = count,
                    ["number"] = n + 1,
                    ["firstTitleId"] = firstId
                }.ToJsonString());

                foreach (var row in next.Children[0])
                {
                    row.Id = null;
                    var due = (DateOnly)row.Get(instSpec, "dueDate")!;
                    row.Set(instSpec, "dueDate", ShiftDate(due, freq, n));
                }

                await GenericCrudEngine.InsertRecordAsync(tx, next, ct);
            }
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetString("sourceType") != "manual")
                throw ProblemException.Conflict("source_document", $"O título {record.GetString("code")} é de um documento ({record.GetString("sourceType")}): mude o documento.");
            var status = record.GetString("status") ?? string.Empty;
            if (status != "open")
                throw GenericCrudEngine.InvalidDocumentStatus(status, "excluir");
            if (record.GetDecimal("paidAmount") > 0m)
                throw ProblemException.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.");
            return Task.CompletedTask;
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, string tenantId)
        {
            var dueFrom = ParseDate(query["dueFrom"].FirstOrDefault(), "dueFrom");
            var dueTo = ParseDate(query["dueTo"].FirstOrDefault(), "dueTo");
            var overdue = string.Equals(query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

            if (dueFrom.HasValue || dueTo.HasValue || overdue)
            {
                where.Push(" and exists (select 1 from active_financial_installment fi where fi.company_uuid = financial_title.company_uuid and fi.title_id = financial_title.id");
                if (dueFrom.HasValue) where.Push(" and fi.due_date >= ").Bind(dueFrom.Value);
                if (dueTo.HasValue) where.Push(" and fi.due_date <= ").Bind(dueTo.Value);
                if (overdue) where.Push(" and fi.status in ('open', 'partial') and fi.due_date < ").Bind(TodayLocal());
                where.Push(")");
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view)
        {
            if (view["installments"] is not JsonArray arr) return;
            var today = TodayLocal();
            foreach (var node in arr)
            {
                if (node is not JsonObject item) continue;
                var amt = TryDec(item["amount"]);
                var paid = TryDec(item["paidAmount"]);
                var status = item["status"]?.GetValue<string>() ?? string.Empty;
                var dueStr = item["dueDate"]?.GetValue<string>();
                var isOverdue = status is ("open" or "partial")
                    && DateOnly.TryParseExact(dueStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
                    && due < today;
                item["remaining"] = Money(Math.Max(amt - paid, 0m));
                item["overdue"] = isOverdue;
            }

            static decimal TryDec(JsonNode? n)
            {
                if (n is not JsonValue jv) return 0m;
                if (jv.TryGetValue<decimal>(out var d)) return d;
                return jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
            }
        }

        public void WriteChildExtraProperties(ChildSpec child, ChildRow row, Utf8JsonWriter writer)
        {
            if (child.JsonName != "installments") return;
            var amt = row.Get(child, "amount") is decimal a ? a : 0m;
            var paid = row.Get(child, "paidAmount") is decimal p ? p : 0m;
            var status = row.Get(child, "status") as string ?? string.Empty;
            var overdue = status is ("open" or "partial") && row.Get(child, "dueDate") is DateOnly due && due < TodayLocal();
            writer.WriteString("remaining", Money(Math.Max(amt - paid, 0m)));
            writer.WriteBoolean("overdue", overdue);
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

            if (string.IsNullOrWhiteSpace(record.GetString("description")))
                record.Set("description", "Transferência entre contas");
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var fromId = record.GetGuid("fromAccountId")!.Value;
            var toId = record.GetGuid("toAccountId")!.Value;
            var amount = record.GetDecimal("amount");
            var date = record.Get("transferDate") as DateOnly? ?? TodayLocal();
            var desc = record.GetString("description") ?? "Transferência entre contas";

            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                fromId, FinanceLedgerService.Debit, amount, "transfer", desc, date, TransferId: record.Id), ct);
            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                toId, FinanceLedgerService.Credit, amount, "transfer", desc, date, TransferId: record.Id), ct);
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var txs = new List<(Guid Id, Guid AccountId, string Direction, decimal Amount, string Description)>();
            await using (var cmd = tx.CreateCommand("""
                select id, account_id, direction, amount, description
                from financial_transaction
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and transfer_id = $2 and reversed_at is null and reversal_of is null
                order by id for update
                """))
            {
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(record.Id!.Value);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    txs.Add((r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.GetString(4)));
            }

            foreach (var t in txs)
            {
                var opposite = t.Direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
                await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                    AccountId: t.AccountId,
                    Direction: opposite,
                    Amount: t.Amount,
                    Kind: "reversal",
                    Description: $"Estorno: {t.Description}",
                    TransactionDate: TodayLocal(),
                    TransferId: record.Id,
                    ReversalOf: t.Id), ct);

                await using var mark = tx.CreateCommand("update financial_transaction set reversed_at = $1 where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and id = $3");
                mark.Parameters.AddWithValue(tx.Now);
                mark.Parameters.AddWithValue(tx.TenantId);
                mark.Parameters.AddWithValue(t.Id);
                await mark.ExecuteNonQueryAsync(ct);
            }
        }
    }
}
