using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec FinancialAccountSpec = new()
    {
        Entity = "FinancialAccount",
        Table = "financial_account",
        Permission = "financial_accounts",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "cash|checking|savings|digital_wallet|card_receivables|investment"),
            new("storeId", "store_id", ColumnKind.Uuid),
            new("bankCode", "bank_code", ColumnKind.Text, Pattern: "[0-9]{3}"),
            new("bankName", "bank_name", ColumnKind.Text, MaxLength: 255),
            new("agency", "agency", ColumnKind.Text, MaxLength: 20),
            new("accountNumber", "account_number", ColumnKind.Text, MaxLength: 30),
            new("pixKey", "pix_key", ColumnKind.Text, MaxLength: 255),
            new("openingBalance", "opening_balance", ColumnKind.Decimal, DecimalScale: 2, DefaultValue: 0m),
            new("openingDate", "opening_date", ColumnKind.Date, DefaultToday: true),
            new("currentBalance", "current_balance", ColumnKind.Decimal, Mode: FieldMode.Derived, DecimalScale: 2, DefaultValue: 0m),
            new("color", "color", ColumnKind.Text, Pattern: "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})"),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name", "bankName"],
        Hooks = new FinancialAccountHooks()
    };

    private sealed class FinancialAccountHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var storeId = record.GetGuid("storeId");
            if (storeId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, StoreSpec, storeId.Value, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var opening = Math.Round(record.GetDecimal("openingBalance"), 2, MidpointRounding.AwayFromZero);
            record.Set("openingBalance", opening);

            if (existing is null)
            {
                record.Set("currentBalance", opening);
                return;
            }

            var oldOpening = existing.GetDecimal("openingBalance");
            if (opening != oldOpening)
            {
                var cmd = tx.Sql("select exists (select 1 from financial_transaction where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and account_id = $2)");
                if ((bool)(await cmd.ExecuteScalarAsync([tx.TenantId, existing.Id!.Value], ct))!)
                    throw ProblemException.Invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.");
            }

            record.Set("currentBalance", Math.Round(existing.GetDecimal("currentBalance") + opening - oldOpening, 2, MidpointRounding.AwayFromZero));
        }
    }
}
