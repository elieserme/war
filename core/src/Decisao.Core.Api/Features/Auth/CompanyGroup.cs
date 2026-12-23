using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Platform;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

public sealed record CompanyEntry(string Id, string LegalName, string TradeName, string Status, bool Billing);
public sealed record CompanyGroup(bool CanCreate, bool CanEdit, CompanyEntry[] Companies);
public sealed record CompanyNames(string LegalName, string TradeName);

public static partial class AuthEndpoints
{
    private static void MapCompanyGroup(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/companies", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            return TypedResults.Ok(await GroupAsync(db, caller.CompanyId, caller, ct));
        }).WithTags("Company").WithSummary("List accessible companies of the current subscription").Produces<CompanyGroup>();

        routes.MapPatch("/v1/companies/current/names", RenameAsync).WithTags("Company")
            .WithSummary("Change company names without replacing tax or address fields").Produces(204);

        var group = routes.MapGroup("/v1/platform/companies/{id}/group").WithTags("Platform");
        group.MapGet("", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            await PlatformShared.RequireOperatorAsync(ctx, db, ct);
            return TypedResults.Ok(await GroupAsync(db, id, null, ct));
        }).WithSummary("List companies in the selected subscription").Produces<CompanyGroup>();
        group.MapPost("", AddAsOperatorAsync).WithSummary("Add a company under the selected billing company")
            .Produces<TenantMembershipSummary>(201);
    }

    private static Task<CompanyGroup> GroupAsync(DbSession db, string id, CallerContext? caller, CancellationToken ct) =>
        db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select c.id, c.legal_name, c.trade_name, c.status, c.id = t.billing_company_id,
                       case when c.id = t.billing_company_id then exists (
                           select 1 from subscription s join plan p on p.id = s.plan_id
                           where s.tenant_id = c.tenant_id and s.status not in ('read_only', 'canceled')
                             and (p.max_stores is null or p.max_stores > (
                                 select count(*) from active_store where tenant_id = s.tenant_id))
                       ) else false end
                from company c join tenant t on t.id = c.tenant_id
                where c.tenant_id = public.core_tenant($1) and c.deleted_at is null
                  and ($2::uuid is null or (c.status = 'active' and exists (
                      select 1 from membership m where m.tenant_id = c.tenant_id and m.company_uuid = c.company_uuid
                      and m.user_id = $2 and m.status = 'active' and m.deleted_at is null)))
                order by c.id = t.billing_company_id desc, c.trade_name, c.id
                """, conn);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.UserId ?? DBNull.Value);
            var items = new List<CompanyEntry>();
            var hasCapacity = false;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                if (reader.GetString(0) == id) hasCapacity = reader.GetBoolean(5);
                items.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
            }
            var current = items.Find(x => x.Id == id) ?? throw ProblemException.NotFound();
            var canCreate = hasCapacity && current.Billing && current.Status == "active" &&
                (caller is null || (caller.Access.Owner && !caller.Access.ReadOnly));
            return new CompanyGroup(canCreate, caller is not null && caller.Can("company.update") && !caller.Access.ReadOnly, [.. items]);
        }, ct);

    private static async Task<IResult> RenameAsync(HttpContext ctx, CompanyNames names, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.update", ct);
        if (string.IsNullOrWhiteSpace(names.LegalName) || names.LegalName.Length > 255)
            throw ProblemException.Invalid("legalName", "Informe a razão social com até 255 caracteres.");
        if (string.IsNullOrWhiteSpace(names.TradeName) || names.TradeName.Length > 255)
            throw ProblemException.Invalid("tradeName", "Informe o nome fantasia com até 255 caracteres.");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            update company set legal_name = $3, trade_name = $4, updated_at = now(), updated_by = $5
            where tenant_id = $1 and company_uuid = $2 and deleted_at is null
            """);
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(names.LegalName.Trim());
        cmd.Parameters.AddWithValue(names.TradeName.Trim());
        cmd.Parameters.AddWithValue(caller.UserId);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw ProblemException.NotFound();
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> AddAsOperatorAsync(HttpContext ctx, string id, SignupCompanyDto req,
        DbSession db, AppSettings settings, CancellationToken ct)
    {
        var actor = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var (cnpj, regime) = ValidateCompany(req);
        var target = Guid.CreateVersion7();
        await using var tx = await db.BeginWriteAsync(cnpj, actor.AccountId, ct);
        Guid tenantId, owner;
        await using (var cmd = tx.CreateCommand("""
            select t.id, m.user_id, set_config('core.tenant_id', t.id::text, true),
                   set_config('core.company_uuid', $2::uuid::text, true)
            from tenant t join company c on c.tenant_id = t.id and c.id = t.billing_company_id
            join membership m on m.tenant_id = c.tenant_id and m.company_uuid = c.company_uuid
            join custom_user u on u.id = m.user_id
            where c.tenant_id = public.core_tenant($1) and c.id = $1 and c.status = 'active'
              and m.status = 'active' and m.is_owner and m.deleted_at is null and u.blocked_at is null
            order by m.joined_at, m.id limit 1 for share of c, m
            """))
        {
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(target);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                throw ProblemException.Conflict("billing_owner_required", "Selecione a titular com proprietário ativo.");
            tenantId = reader.GetGuid(0);
            owner = reader.GetGuid(1);
        }
        await TenantLimits.RequireStoreAsync(tx, tenantId, ct);
        await InsertCompanyAsync(tx, req, cnpj, regime, tenantId, target, settings.SyncGeneration, ct);
        await SeedOwnerAsync(tx, cnpj, owner, ct);
        await PlatformShared.WriteAuditAsync(tx.Connection, tx.Transaction, actor, "company.created", "company", cnpj,
            new JsonObject { ["billingCompanyId"] = id, ["ownerId"] = owner }, tx.Now, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created((string?)null, new TenantMembershipSummary(cnpj, cnpj, req.TradeName.Trim(), [PermissionCatalog.OwnerRole]));
    }
}
