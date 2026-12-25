using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Contracts;

public static partial class ContractsEndpoints
{
    internal sealed record CompanyKey(Guid TenantId, Guid CompanyUuid, CancellationToken CancellationToken);
    internal sealed record StoreKey(Guid TenantId, Guid CompanyUuid, Guid Id, CancellationToken CancellationToken);
    internal sealed record PartnerKey(Guid TenantId, Guid CompanyUuid, Guid Id, bool Supplier, CancellationToken CancellationToken);
    internal sealed record PrintTemplate(string Name, string Body);

    internal sealed record PrintCompany(string Id, string LegalName, string TradeName, string? Street, string? Number,
        string? Complement, string? District, string? City, string? State, string? Phone, string? Email)
    {
        public JsonObject ToJson() => new()
        {
            ["name"] = LegalName,
            ["document"] = Id,
            ["email"] = Email,
            ["phone"] = Phone,
            ["address"] = FormatAddress(Street, Number, null, District, City, State)
        };
    }

    internal sealed record PrintStore(string Name, string? Cnpj, string? OpeningHours, string? Email, string? Phone,
        string? Street, string? Number, string? District, string? City, string? State)
    {
        public JsonObject ToJson() => new()
        {
            ["name"] = Name,
            ["document"] = Cnpj,
            ["email"] = Email,
            ["phone"] = Phone,
            ["address"] = Street is null && City is null ? null : FormatAddress(Street, Number, null, District, City, State),
            ["openingHours"] = OpeningHours
        };
    }

    internal sealed record PrintPartner(string Name, string? Document, string? StateRegistration, string? Email,
        string? Phone, string? Mobile, string? Street, string? Number, string? Complement, string? District,
        string? City, string? State)
    {
        public string? Address => FormatAddress(Street, Number, Complement, District, City, State);

        public JsonObject ToJson(string? phone) => new()
        {
            ["name"] = Name,
            ["document"] = Document,
            ["email"] = Email,
            ["phone"] = phone,
            ["address"] = Address
        };
    }

    [DapperAot]
    internal static Task<PrintCompany?> LoadCompanyAsync(NpgsqlConnection conn, ITenantContext caller, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<PrintCompany>("""
            select id, legal_name as LegalName, trade_name as TradeName, street, number, complement, district,
                   city, state, phone, email
            from public.company
            where tenant_id = @TenantId and company_uuid = @CompanyUuid and deleted_at is null
            """, new CompanyKey(caller.TenantId, caller.CompanyUuid, ct));

    [DapperAot]
    internal static Task<PrintStore?> LoadStoreAsync(NpgsqlConnection conn, ITenantContext caller, Guid? id, CancellationToken ct) =>
        id is null ? Task.FromResult<PrintStore?>(null) :
        conn.QuerySingleOrDefaultAsync<PrintStore>("""
            select name, cnpj, opening_hours as OpeningHours, email, phone, street, number, district, city, state
            from active_store
            where tenant_id = @TenantId and company_uuid = @CompanyUuid and id = @Id
            """, new StoreKey(caller.TenantId, caller.CompanyUuid, id.Value, ct));

    [DapperAot]
    internal static Task<PrintPartner?> LoadPartnerAsync(NpgsqlConnection conn, ITenantContext caller, Guid? id,
        CancellationToken ct, bool supplier = false) =>
        id is null ? Task.FromResult<PrintPartner?>(null) :
        conn.QuerySingleOrDefaultAsync<PrintPartner>("""
            select p.name, p.document, p.state_registration as StateRegistration, p.email, p.phone, p.mobile,
                   a.street, a.number, case when @Supplier then null else a.complement end as complement,
                   a.district, a.city, a.state
            from active_partner p
            left join lateral (
                select street, number, complement, district, city, state
                from active_partner_address
                where tenant_id = @TenantId and company_uuid = @CompanyUuid and partner_id = p.id
                order by is_default desc, (kind = 'main') desc, case when @Supplier then created_at end, id
                limit 1
            ) a on true
            where p.tenant_id = @TenantId and p.company_uuid = @CompanyUuid and p.id = @Id
            """, new PartnerKey(caller.TenantId, caller.CompanyUuid, id.Value, supplier, ct));

    internal static async Task<JsonObject> BuildPrintContractAsync(NpgsqlConnection conn, ITenantContext caller,
        string kind, PrintCompany? company, PrintStore? store, PrintPartner? partner,
        Dictionary<string, string> extraValues, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var nowBrasilia = DateTimeOffset.UtcNow.AddHours(-3);
        values["data"] = nowBrasilia.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        values["data_extenso"] = $"{nowBrasilia.Day} de {Months[nowBrasilia.Month - 1]} de {nowBrasilia.Year}";

        if (company is not null)
        {
            values["empresa.nome"] = company.LegalName;
            values["empresa.fantasia"] = company.TradeName;
            values["empresa.documento"] = FormatDocument(company.Id);
            values["empresa.endereco"] = FormatAddress(company.Street, company.Number, company.Complement,
                company.District, company.City, company.State) ?? string.Empty;
            values["empresa.telefone"] = FormatPhone(company.Phone);
            values["empresa.email"] = company.Email ?? string.Empty;
            values["empresa.cidade"] = FormatCity(company.City, company.State);
        }
        values["loja.nome"] = store?.Name ?? string.Empty;
        if (partner is not null)
        {
            values["cliente.nome"] = partner.Name;
            values["cliente.documento"] = FormatDocument(partner.Document);
            values["cliente.rg_ie"] = partner.StateRegistration ?? string.Empty;
            values["cliente.email"] = partner.Email ?? string.Empty;
            values["cliente.telefone"] = FormatPhone(string.IsNullOrWhiteSpace(partner.Mobile) ? partner.Phone : partner.Mobile);
            values["cliente.endereco"] = partner.Address ?? string.Empty;
        }
        foreach (var (key, value) in extraValues)
            values[key] = value;

        var template = await DbSession.ReadScopedAsync(conn, caller, """
            select name, body from active_contract_template
            where tenant_id = $1 and company_uuid = $2 and kind = $3
            limit 1
            """, [caller.TenantId, caller.CompanyUuid, kind],
            static async (reader, token) => await reader.ReadAsync(token)
                ? new PrintTemplate(reader.GetString(0), reader.GetString(1))
                : null, ct);
        var body = template?.Body ?? (kind == KindSale ? DefaultSaleContractBody : DefaultServiceOrderContractBody);
        return new JsonObject
        {
            ["kind"] = kind,
            ["name"] = template?.Name ?? (kind == KindSale ? "Contrato de compra e venda" : "Contrato de prestação de serviços"),
            ["body"] = RenderTemplate(body, values)
        };
    }
}
