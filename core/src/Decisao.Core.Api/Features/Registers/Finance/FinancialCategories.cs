using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec FinancialCategorySpec = new()
    {
        Entity = "FinancialCategory",
        Table = "financial_category",
        Permission = "financial_categories",
        Fields =
        [
            new("parentId", "parent_id", ColumnKind.Uuid),
            new("code", "code", ColumnKind.Text, MaxLength: 50),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "income|expense"),
            new("dreGroup", "dre_group", ColumnKind.Text, ExactFilter: true,
                Pattern: "gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other"),
            new("isSystem", "is_system", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["code", "name"],
        Hooks = new FinancialCategoryHooks()
    };

    private sealed class FinancialCategoryHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            record.Set("isSystem", existing is not null && existing.GetBool("isSystem"));
            var parentId = record.GetGuid("parentId");
            if (parentId is null) return;

            var parent = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, FinancialCategorySpec, parentId.Value, false, ct);
            if (parent is null)
                throw ProblemException.Invalid("parentId", "Categoria pai não encontrada.");

            if (parent.GetString("kind") != record.GetString("kind"))
                throw ProblemException.Invalid("parentId", "A categoria pai deve ser do mesmo tipo.");

            if (record.Id.HasValue)
            {
                // The direct parent was already loaded to validate its kind.
                var seen = new HashSet<Guid> { record.Id.Value };
                if (!seen.Add(parentId.Value))
                    throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");
                var cursor = parent.GetGuid("parentId");
                while (cursor.HasValue)
                {
                    if (!seen.Add(cursor.Value))
                        throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");
                    var pCmd = tx.Sql("select parent_id from active_financial_category where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
                    var val = await pCmd.ExecuteScalarAsync([tx.TenantId, cursor.Value], ct);
                    cursor = val is Guid g ? g : null;
                }
            }
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetBool("isSystem"))
                throw ProblemException.Conflict("system_record", "Categorias do sistema não podem ser excluídas.");
            return Task.CompletedTask;
        }
    }
}
