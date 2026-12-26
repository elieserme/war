using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec PaymentMethodSpec = new()
    {
        Entity = "PaymentMethod",
        Table = "payment_method",
        Permission = "payment_methods",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other"),
            new("financialAccountId", "financial_account_id", ColumnKind.Uuid),
            new("feePercent", "fee_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
            new("daysToSettle", "days_to_settle", ColumnKind.Int, MinValue: 0, MaxValue: 365, DefaultValue: 0),
            new("maxInstallments", "max_installments", ColumnKind.SmallInt, MinValue: 1, MaxValue: 48, DefaultValue: (short)1),
            new("generatesReceivable", "generates_receivable", ColumnKind.Bool, DefaultValue: false),
            new("allowsChange", "allows_change", ColumnKind.Bool, DefaultValue: false),
            new("availableInPos", "available_in_pos", ColumnKind.Bool, DefaultValue: true),
            new("sortOrder", "sort_order", ColumnKind.Int, DefaultValue: 0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name"],
        Hooks = new PaymentMethodHooks()
    };

    private sealed class PaymentMethodHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var accountId = record.GetGuid("financialAccountId");
            if (accountId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, FinancialAccountSpec, accountId.Value, ct))
                throw ProblemException.Invalid("financialAccountId", "Conta financeira não encontrada.");
        }
    }
}
