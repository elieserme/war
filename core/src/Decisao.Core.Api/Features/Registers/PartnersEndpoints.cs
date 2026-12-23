using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Registers;

public sealed record PartnerSummaryResponse(
    [property: JsonPropertyName("partnerId")] Guid PartnerId,
    [property: JsonPropertyName("totalSold")] string TotalSold,
    [property: JsonPropertyName("salesCount")] long SalesCount,
    [property: JsonPropertyName("lastSaleAt")] string? LastSaleAt,
    [property: JsonPropertyName("totalPurchased")] string TotalPurchased,
    [property: JsonPropertyName("receiptsCount")] long ReceiptsCount,
    [property: JsonPropertyName("openReceivable")] string OpenReceivable,
    [property: JsonPropertyName("overdueReceivable")] string OverdueReceivable,
    [property: JsonPropertyName("openPayable")] string OpenPayable,
    [property: JsonPropertyName("openServiceOrders")] long OpenServiceOrders);

/// <summary>
/// Port of api/internal/registers/partners.go.
/// </summary>
public static class PartnersEndpoints
{
    private const string BrazilianStatesPattern = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

    private static string? DigitsOrNull(string s)
    {
        var d = DocumentValidator.DigitsOnly(s);
        return d.Length == 0 ? null : d;
    }

    private static string? NormalizeDocumentOrNull(string s)
    {
        var n = DocumentValidator.NormalizeCnpj(s);
        return n.Length == 0 ? null : n;
    }

    private static string? EmailOrNull(string s)
    {
        var e = DocumentValidator.NormalizeEmail(s);
        return e.Length == 0 ? null : e;
    }

    private static string? TrimUpper(string s) => s.Trim().ToUpperInvariant();

    public static readonly ResourceSpec PartnerSpec = new()
    {
        Entity = "Partner",
        Table = "partner",
        Permission = "partners",
        ClientIds = true,
        Fields =
        [
            new("code", "code", ColumnKind.Text, MaxLength: 50),
            new("personType", "person_type", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "individual|company"),
            new("document", "document", ColumnKind.Text, Transform: NormalizeDocumentOrNull),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("tradeName", "trade_name", ColumnKind.Text, MaxLength: 255),
            new("stateRegistration", "state_registration", ColumnKind.Text, MaxLength: 30),
            new("ieIndicator", "ie_indicator", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "contributor|exempt|non_contributor", DefaultValue: "non_contributor"),
            new("municipalRegistration", "municipal_registration", ColumnKind.Text, MaxLength: 30),
            new("birthDate", "birth_date", ColumnKind.Date),
            new("email", "email", ColumnKind.Text, MaxLength: 255, Transform: EmailOrNull),
            new("phone", "phone", ColumnKind.Text, MaxLength: 20),
            new("mobile", "mobile", ColumnKind.Text, MaxLength: 20),
            new("whatsapp", "whatsapp", ColumnKind.Text, MaxLength: 20),
            new("isCustomer", "is_customer", ColumnKind.Bool, DefaultValue: true),
            new("isSupplier", "is_supplier", ColumnKind.Bool, DefaultValue: false),
            new("creditLimit", "credit_limit", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("defaultPaymentTermId", "default_payment_term_id", ColumnKind.Uuid),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("tags", "tags", ColumnKind.TextList, MaxLength: 50, DefaultValue: Array.Empty<string>()),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        Children =
        [
            new("addresses", "partner_address", "partner_id", "is_default desc, id",
            [
                new("kind", "kind", ColumnKind.Text, Required: true, Pattern: "main|billing|shipping|other", DefaultValue: "main"),
                new("zipCode", "zip_code", ColumnKind.Text, Pattern: "[0-9]{8}", PatternMessage: "CEP deve ter 8 dígitos.", Transform: DigitsOrNull),
                new("street", "street", ColumnKind.Text, NotBlank: true, MaxLength: 255),
                new("number", "number", ColumnKind.Text, MaxLength: 20),
                new("complement", "complement", ColumnKind.Text, MaxLength: 255),
                new("district", "district", ColumnKind.Text, MaxLength: 255),
                new("city", "city", ColumnKind.Text, NotBlank: true, MaxLength: 255),
                new("cityIbgeCode", "city_ibge_code", ColumnKind.Text, Pattern: "[0-9]{7}"),
                new("state", "state", ColumnKind.Text, Required: true, Pattern: BrazilianStatesPattern, PatternMessage: "UF inválida.", Transform: TrimUpper),
                new("country", "country", ColumnKind.Text, Required: true, Pattern: "[A-Z]{2}", DefaultValue: "BR"),
                new("isDefault", "is_default", ColumnKind.Bool, DefaultValue: false),
            ]),
            new("contacts", "partner_contact", "partner_id", "id",
            [
                new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
                new("role", "role", ColumnKind.Text, MaxLength: 255),
                new("email", "email", ColumnKind.Text, MaxLength: 255, Transform: EmailOrNull),
                new("phone", "phone", ColumnKind.Text, MaxLength: 20),
                new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            ])
        ],
        SearchJsonFields = ["name", "tradeName", "document", "email", "phone", "mobile"],
        Hooks = new PartnerHooks()
    };

    public static void MapPartnersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/partners/lookup", LookupPartnerAsync)
            .WithTags("Partners")
            .WithSummary("Lookup partner by CPF or CNPJ");

        routes.MapGet("/v1/partners/{id:guid}/summary", GetPartnerSummaryAsync)
            .WithTags("Partners")
            .WithSummary("Get partner sales, purchases, financial, and service order summary");

        routes.MapCrudResource("/v1/partners", PartnerSpec, "Partners");
    }

    private static async Task<IResult> LookupPartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, PartnerSpec.ActionPermission("read"), ct);
        var raw = ctx.Request.Query["document"].FirstOrDefault() ?? string.Empty;
        var doc = DocumentValidator.NormalizeCnpj(raw);
        if (string.IsNullOrEmpty(doc))
            throw ProblemException.Invalid("document", "Informe o documento.");

        var record = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cols = "id, " + string.Join(", ", PartnerSpec.Fields.Select(f => f.SqlColumn));
            await using var cmd = new NpgsqlCommand($"select {cols} from active_partner where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and document = $2 limit 1", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(doc);
            var rows = await GenericCrudEngine.ReadRecordsAsync(cmd, PartnerSpec, token);
            if (rows.Count == 0) return null;
            await GenericCrudEngine.LoadChildrenAsync(conn, caller.CompanyId, rows, token);
            return rows[0];
        }, ct);

        if (record is null) throw ProblemException.NotFound();
        return Results.Text(GenericCrudEngine.PresentRecord(caller, record, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> GetPartnerSummaryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, PartnerSpec.ActionPermission("read"), ct);

        var summary = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            if (!await GenericCrudEngine.ExistsAsync(conn, null, caller.CompanyId, PartnerSpec, id, token))
                throw ProblemException.NotFound();

            decimal sold = 0m, purchased = 0m, receivable = 0m, overdue = 0m, payable = 0m;
            long salesCount = 0, receiptsCount = 0, openServiceOrders = 0;
            DateTimeOffset? lastSaleAt = null;

            if (caller.Can("sales.read"))
            {
                var qb = new SqlQueryBuilder("select coalesce(sum(total), 0), count(*), max(completed_at) from active_sales_order where tenant_id = ")
                    .BindTenant(caller).Push(" and customer_id = ").Bind(id).Push(" and status = 'completed'");
                if (!caller.Can("sales.view_all"))
                    qb.Push(" and seller_id = ").Bind(caller.UserId);
                if (caller.HasStoreRestriction)
                    qb.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");

                await using var cmd = qb.BuildCommand(conn);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    sold = r.GetDecimal(0);
                    salesCount = r.GetInt64(1);
                    lastSaleAt = r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2);
                }
            }

            if (caller.Can("purchase_receipts.read"))
            {
                var qb = new SqlQueryBuilder("select coalesce(sum(total), 0), count(*) from active_purchase_receipt where tenant_id = ")
                    .BindTenant(caller).Push(" and supplier_id = ").Bind(id).Push(" and status = 'confirmed'");
                if (caller.HasStoreRestriction)
                    qb.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");

                await using var cmd = qb.BuildCommand(conn);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    purchased = r.GetDecimal(0);
                    receiptsCount = r.GetInt64(1);
                }
            }

            if (caller.Can("financial_titles.read"))
            {
                await using var cmd = new NpgsqlCommand("""
                    select coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'receivable'), 0),
                           coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'receivable' and i.due_date < $2), 0),
                           coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'payable'), 0)
                    from active_financial_installment i
                    join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
                    where i.tenant_id = public.core_tenant($3) and i.company_uuid = public.core_company($3) and t.partner_id = $1 and i.status in ('open', 'partial')
                    """, conn);
                cmd.Parameters.AddWithValue(id);
                cmd.Parameters.AddWithValue(DateOnly.FromDateTime(DateTime.UtcNow));
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    receivable = r.GetDecimal(0);
                    overdue = r.GetDecimal(1);
                    payable = r.GetDecimal(2);
                }
            }

            if (caller.Can("service_orders.read"))
            {
                var qb = new SqlQueryBuilder("select count(*) from active_service_order where tenant_id = ")
                    .BindTenant(caller).Push(" and customer_id = ").Bind(id).Push(" and status not in ('delivered', 'cancelled')");
                if (!caller.Can("service_orders.view_all"))
                    qb.Push(" and (technician_id = ").Bind(caller.UserId).Push(" or attendant_id = ").Bind(caller.UserId).Push(")");
                if (caller.HasStoreRestriction)
                    qb.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");

                await using var cmd = qb.BuildCommand(conn);
                openServiceOrders = (long)(await cmd.ExecuteScalarAsync(token))!;
            }

            return new PartnerSummaryResponse(
                id,
                Money(sold),
                salesCount,
                lastSaleAt?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                Money(purchased),
                receiptsCount,
                Money(receivable),
                Money(overdue),
                Money(payable),
                openServiceOrders);
        }, ct);

        return Results.Ok(summary);
    }

    private static string Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    private sealed class PartnerHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (!record.GetBool("isCustomer") && !record.GetBool("isSupplier"))
                throw ProblemException.Invalid("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.");

            var doc = record.GetString("document");
            if (!string.IsNullOrEmpty(doc))
            {
                var personType = record.GetString("personType");
                if (personType == "individual")
                {
                    if (!DocumentValidator.IsValidCpf(doc))
                        throw ProblemException.Invalid("document", "CPF inválido.");
                }
                else if (!DocumentValidator.IsValidCnpj(doc))
                {
                    throw ProblemException.Invalid("document", "CNPJ inválido.");
                }
            }

            var birthDate = record.Get("birthDate") as DateOnly?;
            if (birthDate.HasValue && birthDate.Value >= DateOnly.FromDateTime(DateTime.UtcNow))
                throw ProblemException.Invalid("birthDate", "A data de nascimento deve estar no passado.");

            var termId = record.GetGuid("defaultPaymentTermId");
            if (termId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, termId.Value, ct))
                throw ProblemException.Invalid("defaultPaymentTermId", "Condição de pagamento não encontrada.");

            if (record.Children[0].Count > 50)
                throw ProblemException.Invalid("addresses", "Máximo de 50 endereços.");
            if (record.Children[1].Count > 50)
                throw ProblemException.Invalid("contacts", "Máximo de 50 contatos.");

            var addrSpec = PartnerSpec.Children[0];
            var defaultCount = record.Children[0].Count(a => a.Get(addrSpec, "isDefault") is true);
            if (defaultCount > 1)
                throw ProblemException.Invalid("addresses", "Só um endereço pode ser o padrão.");
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view)
        {
            if (view["addresses"] is not JsonArray arr || arr.Count <= 1) return;

            var items = new List<JsonNode>(arr.Count);
            while (arr.Count > 0)
            {
                var node = arr[0]!;
                arr.RemoveAt(0);
                items.Add(node);
            }

            foreach (var item in items.OrderBy(n => (n as JsonObject)?["isDefault"]?.GetValue<bool>() == true ? 0 : 1))
                arr.Add(item);
        }
    }
}
