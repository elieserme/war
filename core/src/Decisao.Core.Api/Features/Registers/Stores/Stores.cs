using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec StoreSpec = new()
    {
        Entity = "Store",
        Table = "store",
        Permission = "stores",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper),
            new("cnpj", "cnpj", ColumnKind.Text, Transform: NormalizeCnpjOrNull),
            new("openingHours", "opening_hours", ColumnKind.Text, MaxLength: 500),
            new("stateRegistration", "state_registration", ColumnKind.Text, MaxLength: 30),
            new("email", "email", ColumnKind.Text, MaxLength: 255, Transform: EmailOrNull),
            new("phone", "phone", ColumnKind.Text, MaxLength: 20),
            new("zipCode", "zip_code", ColumnKind.Text, Pattern: "[0-9]{8}", PatternMessage: "CEP deve ter 8 dígitos.", Transform: DigitsOrNull),
            new("street", "street", ColumnKind.Text, MaxLength: 255),
            new("number", "number", ColumnKind.Text, MaxLength: 20),
            new("complement", "complement", ColumnKind.Text, MaxLength: 255),
            new("district", "district", ColumnKind.Text, MaxLength: 255),
            new("city", "city", ColumnKind.Text, MaxLength: 255),
            new("cityIbgeCode", "city_ibge_code", ColumnKind.Text, Pattern: "[0-9]{7}"),
            new("state", "state", ColumnKind.Text, Pattern: BrazilianStatesPattern, PatternMessage: "UF inválida.", Transform: TrimUpper),
            new("imagePath", "image_path", ColumnKind.Text, Mode: FieldMode.Hidden),
            new("isHeadquarters", "is_headquarters", ColumnKind.Bool, DefaultValue: false),
        ],
        SearchJsonFields = ["name", "cnpj", "city"],
        Hooks = new StoreHooks()
    };

    private sealed class StoreHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is null)
                await TenantLimits.RequireStoreAsync(tx, caller.TenantId, ct);

            if (!record.ProvidedFields.Contains("isHeadquarters") && existing is not null)
                record.Set("isHeadquarters", existing.Get("isHeadquarters"));

            var cnpj = record.GetString("cnpj");
            if (!string.IsNullOrEmpty(cnpj) && !DocumentValidator.IsValidCnpj(cnpj))
                throw ProblemException.Invalid("cnpj", "CNPJ inválido.");

            var email = record.GetString("email");
            if (!string.IsNullOrEmpty(email) && !DocumentValidator.IsValidEmail(email))
                throw ProblemException.Invalid("email", "Informe um e-mail válido.");

            if (record.GetBool("isHeadquarters"))
            {
                record.Id ??= Guid.CreateVersion7();
                await tx.Sql("update active_store set is_headquarters = false where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and is_headquarters and id <> $2").ExecuteAsync([tx.TenantId, record.Id.Value], ct);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            // The default warehouse and store must be committed and audited together.
            var usedCodes = new HashSet<string>(StringComparer.Ordinal);
            var codes = tx.Sql("""
                select code, store_id from active_warehouse
                where tenant_id = $1 and company_uuid = $2
                """);
            await using (var reader = await codes.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid], cancellationToken: ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    if (reader.GetGuid(1) == record.Id!.Value) return;
                    usedCodes.Add(reader.GetString(0));
                }
            }

            var n = 1;
            string code;
            do { code = $"D{n++:D2}"; } while (usedCodes.Contains(code));

            var wh = new CrudRecord(WarehouseSpec);
            wh.Set("storeId", record.Id!.Value);
            wh.Set("code", code);
            wh.Set("name", "Principal");
            wh.Set("isDefault", true);
            wh.Set("allowSale", true);
            wh.Set("active", true);
            await GenericCrudEngine.InsertRecordAsync(tx, wh, ct);
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services) =>
            ImageProperties.Present(record, view, services);

        public void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services) =>
            ImageProperties.Write(record, writer, services);
    }
}
