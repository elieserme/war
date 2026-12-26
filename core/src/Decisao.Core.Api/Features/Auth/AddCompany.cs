using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private const string TermsVersion = "1";

    private static async Task<IResult> AddCompanyAsync(HttpContext ctx, SignupCompanyDto req,
        DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "companies.create", ct);
        if (!caller.Access.Owner)
            throw ProblemException.Forbidden("forbidden", "Somente o proprietário pode cadastrar empresas.");

        var (cnpj, regime) = ValidateCompany(req);
        var target = Guid.CreateVersion7();
        await using var tx = await db.BeginWriteAsync(cnpj, caller.UserId, ct);
        {
            var scope = tx.Sql("""
                select set_config('core.tenant_id', $1::uuid::text, true),
                       set_config('core.company_uuid', $5::uuid::text, true)
                from public.tenant t
                join public.company c on c.tenant_id = t.id and c.id = t.billing_company_id
                join public.membership m on m.tenant_id = c.tenant_id and m.company_uuid = c.company_uuid
                where t.id = $1 and c.company_uuid = $2 and m.id = $3 and m.user_id = $4
                  and c.status = 'active' and c.deleted_at is null
                  and m.is_owner and m.status = 'active' and m.deleted_at is null
                for share of c, m
                """);
            if (await scope.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, caller.MembershipId, caller.UserId, target], ct) is null)
                throw ProblemException.Forbidden("forbidden", "Cadastre a empresa pela conta proprietária da assinatura.");
        }

        await TenantLimits.RequireStoreAsync(tx, caller.TenantId, ct);
        await InsertCompanyAsync(tx, req, cnpj, regime, caller.TenantId, target, settings.SyncGeneration, ct);
        await SeedOwnerAsync(tx, cnpj, caller.UserId, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created((string?)null, new TenantMembershipSummary(cnpj, cnpj, req.TradeName.Trim(), [PermissionCatalog.OwnerRole]));
    }

    private static (string Cnpj, string Regime) ValidateCompany(SignupCompanyDto req)
    {
        var cnpj = DocumentValidator.NormalizeCnpj(req.Cnpj ?? string.Empty);
        var regime = string.IsNullOrWhiteSpace(req.TaxRegime) ? "simples_nacional" : req.TaxRegime.Trim();
        if (!DocumentValidator.IsValidCnpj(cnpj)) throw ProblemException.Invalid("cnpj", "CNPJ inválido.");
        if (string.IsNullOrWhiteSpace(req.LegalName)) throw ProblemException.Invalid("legalName", "Informe a razão social.");
        if (string.IsNullOrWhiteSpace(req.TradeName)) throw ProblemException.Invalid("tradeName", "Informe o nome fantasia.");
        if (!ValidTaxRegimes.Contains(regime)) throw ProblemException.Invalid("taxRegime", "Regime tributário inválido.");
        if (!string.IsNullOrWhiteSpace(req.Email) && !DocumentValidator.IsValidEmail(req.Email))
            throw ProblemException.Invalid("email", "E-mail inválido.");

        return (cnpj, regime);
    }

    private static async Task InsertCompanyAsync(DbWriteTx tx, SignupCompanyDto company, string cnpj,
        string taxRegime, Guid? tenantId, Guid? companyUuid, string generation, CancellationToken ct)
    {
        var addr = company.Address;
        var companyEmail = string.IsNullOrWhiteSpace(company.Email) ? null : DocumentValidator.NormalizeEmail(company.Email);

        {
            var cmd = tx.Sql("""
                insert into public.company (id, created_at, updated_at, legal_name, trade_name, tax_regime, state_registration, email, phone,
                    zip_code, street, number, complement, district, city, city_ibge_code, state, terms_version, last_access_at, tenant_id, company_uuid, sync_generation)
                values ($1, $2, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $2, $18, coalesce($19, uuidv7()), $20)
                on conflict (id) do nothing
                returning set_config('core.tenant_id', tenant_id::text, true),
                          set_config('core.company_uuid', company_uuid::text, true)
                """);
            if (await cmd.ExecuteScalarAsync([
                cnpj,
                tx.Now,
                company.LegalName.Trim(),
                company.TradeName.Trim(),
                taxRegime,
                company.StateRegistration,
                companyEmail,
                company.Phone,
                addr?.ZipCode,
                addr?.Street,
                addr?.Number,
                addr?.Complement,
                addr?.District,
                addr?.City,
                addr?.CityIbgeCode,
                addr?.State,
                TermsVersion,
                PgSql.Typed(NpgsqlDbType.Uuid, tenantId),
                PgSql.Typed(NpgsqlDbType.Uuid, companyUuid),
                generation
            ], ct) is null)
                throw ProblemException.Conflict("company_already_registered", "Empresa já cadastrada.");
        }
    }

    private static async Task SeedOwnerAsync(DbWriteTx tx, string cnpj, Guid userId, CancellationToken ct)
    {
        tx.Auditing = false;
        var ownerRoleId = await CompanySeeder.SeedAsync(tx, cnpj, ct);
        tx.Auditing = true;

        var membershipId = Guid.CreateVersion7();
        await tx.Sql("""
            insert into membership (company_uuid, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner, joined_at)
            values (public.core_company($1), $2, $3, null, $3, null, $4, 'active', true, $3)
            """).ExecuteAsync([cnpj, membershipId, tx.Now, userId], ct);

        await tx.Sql("insert into membership_role (company_uuid, membership_id, role_id) values (public.core_company($1), $2, $3)").ExecuteAsync([cnpj, membershipId, ownerRoleId], ct);

        await tx.Sql("""
            insert into public.user_company (membership_id, user_id, company_id, status, roles)
            values ($1, $2, $3, 'active', $4)
            """).ExecuteAsync([membershipId, userId, cnpj, new[] { PermissionCatalog.OwnerRole }], ct);

        // Audit membership creation
        var membershipSnap = new JsonObject
        {
            ["id"] = membershipId.ToString(),
            ["userId"] = userId.ToString(),
            ["status"] = "active",
            ["isOwner"] = true,
            ["joinedAt"] = FormatInstant(tx.Now),
        };
        await tx.AuditAsync("Membership", membershipId, AuditRevType.Create, membershipSnap.ToJsonString(), ct);
    }
}
