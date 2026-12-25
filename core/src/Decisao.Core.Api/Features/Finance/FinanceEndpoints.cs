using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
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
            new("creditedAmount", "credited_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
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
                new("creditedAmount", "credited_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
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

    internal sealed record FinanceKey(Guid TenantId, Guid CompanyUuid, Guid Id, CancellationToken CancellationToken);

    private const string InstallmentSelectCols = """
        i.id, i.title_id, t.code, t.kind, t.description, t.partner_id, p.name, t.category_id,
        i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount,
        i.status, i.paid_at, i.payment_method_id, t.source_type, t.source_id, i.credited_amount
        """;

    private const string InstallmentFromSql = """
        from active_financial_installment i
        join active_financial_title t on t.tenant_id = i.tenant_id and t.company_uuid = i.company_uuid and t.id = i.title_id
        left join active_partner p on p.tenant_id = t.tenant_id and p.company_uuid = t.company_uuid and p.id = t.partner_id
        """;

    private static DateOnly TodayLocal() => BusinessDate.Today;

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
        inst.MapPost("/{id:guid}/settle", SettleOneAsync)
            .Produces<FinancialInstallmentResponse>()
            .WithSummary("Settle (pay/receive) an open or partial installment");
        inst.MapPost("/settle-batch", SettleBatchAsync)
            .Produces<FinancialInstallmentResponse[]>()
            .WithSummary("Settle multiple installments in one transaction");

        var txGroup = routes.MapGroup("/v1/financial-transactions").WithTags("FinancialTransactions");
        txGroup.MapGet("", ListTransactionsAsync).WithSummary("List financial transactions");
        txGroup.MapPost("", CreateTransactionAsync).WithSummary("Create a manual financial transaction");
        txGroup.MapGet("/{id:guid}", GetTransactionAsync).WithSummary("Get financial transaction by id");
        txGroup.MapPost("/{id:guid}/reverse", ReverseTransactionAsync)
            .Produces<FinancialTransactionResponse>()
            .WithSummary("Reverse a financial transaction");

        routes.MapCrudResource("/v1/financial-transfers", TransferSpec, "FinancialTransfers");
    }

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
}
