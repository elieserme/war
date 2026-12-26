using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec ProductCategorySpec = new()
    {
        Entity = "ProductCategory",
        Table = "product_category",
        RowSecurity = true,
        Permission = "categories",
        Fields =
        [
            new("parentId", "parent_id", ColumnKind.Uuid),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("slug", "slug", ColumnKind.Text, MaxLength: 255, Pattern: "[a-z0-9]+(-[a-z0-9]+)*", PatternMessage: "Use letras minúsculas, números e hífens.", Transform: BlankToNull),
            new("description", "description", ColumnKind.Text, MaxLength: 5000),
            new("imagePath", "image_path", ColumnKind.Text, Mode: FieldMode.Hidden),
            new("sortOrder", "sort_order", ColumnKind.Int, DefaultValue: 0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name", "slug"],
        Hooks = new ProductCategoryHooks()
    };

    private sealed class ProductCategoryHooks : IResourceHooks
    {
        private const int MaxDepth = 3;

        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(record.GetString("slug")))
                record.Set("slug", DocumentValidator.ToSlug(record.GetString("name") ?? string.Empty));

            var parentId = record.GetGuid("parentId");
            if (parentId is null) return;

            // Keep the direct parent locked until commit while reading its parent in the same query.
            var parent = tx.Sql("""
                select parent_id from active_product_category
                where tenant_id = $1 and company_uuid = $2 and id = $3
                for share
                """);
            Guid? ancestor;
            await using (var reader = await parent.ExecuteReaderAsync(
                [caller.TenantId, caller.CompanyUuid, parentId.Value], cancellationToken: ct))
            {
                if (!await reader.ReadAsync(ct))
                    throw ProblemException.Invalid("parentId", "Categoria pai não encontrada.");
                ancestor = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            }

            if (parentId == record.Id)
                throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");

            var depth = 2;
            while (ancestor.HasValue)
            {
                if (ancestor == record.Id)
                    throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");
                if (++depth > MaxDepth)
                    throw ProblemException.Invalid("parentId", $"Máximo de {MaxDepth} níveis.");

                var cmd = tx.Sql("""
                    select parent_id from active_product_category
                    where tenant_id = $1 and company_uuid = $2 and id = $3
                    """);
                var value = await cmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, ancestor.Value], ct);
                ancestor = value is Guid id ? id : null;
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services) =>
            ImageProperties.Present(record, view, services);

        public void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services) =>
            ImageProperties.Write(record, writer, services);
    }
}
