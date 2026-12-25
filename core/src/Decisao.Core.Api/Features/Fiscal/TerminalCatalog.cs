using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record TerminalProduct(string Name, string Sku, string Unit, string? Barcode, string Ncm, string? Cest,
    int Origin, string Cfop, string Csosn, string Pis, string Cofins, decimal Price, decimal Quantity, decimal Discount);
public sealed record TerminalCatalogView(DateOnly Date, int Revision, long RuleRevision, Dictionary<Guid, TerminalProduct> Items);

internal static class TerminalCatalog
{
    internal static async Task<IResult> ReadAsync(Guid storeId, [Microsoft.AspNetCore.Mvc.FromBody] Guid[] ids, HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        caller.Require("products.read");
        caller.Require("fiscal.issue");
        caller.Require("sales.offline");
        ctx.Response.Headers.CacheControl = "no-store";
        if (ids.Length is 0 or > 250)
            throw new ProblemException(422, "invalid_products", "Lote inválido", "Envie entre 1 e 250 produtos.");

        var result = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            LoadAsync(conn, null, caller, storeId, ids, null, token), ct);
        return TypedResults.Ok(result);
    }

    internal static async Task<TerminalCatalogView> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx,
        CallerContext caller, Guid storeId, Guid[] ids, DateOnly? issued, CancellationToken token)
    {
        // One snapshot for the local date, issuer, append-only rule count and selected products.
        // Apply expiry after selecting the newest version so a closed predecessor never returns.
        var batch = tx is null ? DbSession.CreateScopedRead(conn, caller) : new PgReadBatch(conn, tx);
        batch.Add("""
            with profile as (
                select i.state, i.regime, i.revision, coalesce($5::date, (now() at time zone 'America/Sao_Paulo')::date) as day,
                       (select count(*) from fiscal_tax_rule
                        where tenant_id = $1 and company_uuid = $2 and store_id = $3 and deleted_at is null) as rule_revision
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                    and i.deleted_at is null and s.deleted_at is null
            )
            select i.state, i.day, i.revision, i.rule_revision, p.id, p.name, p.sku, u.code, p.barcode,
                   p.ncm, p.cest, p.origin, rule.policy
            from profile i
            left join product p on p.tenant_id = $1 and p.company_uuid = $2 and p.id = any($4)
                and p.active and p.deleted_at is null and p.kind = 'product' and p.ncm is not null
                and length(p.name) between 1 and 120 and length(p.sku) between 1 and 60
                and (p.barcode is null or p.barcode ~ '^([0-9]{8}|[0-9]{12,14})$')
            left join unit u on (u.tenant_id,u.company_uuid,u.id) = (p.tenant_id,p.company_uuid,p.unit_id)
                and u.deleted_at is null and length(u.code) between 1 and 6
            left join lateral (
                select r.policy, r.valid_until from fiscal_tax_rule r
                where r.tenant_id = $1 and r.company_uuid = $2 and r.store_id = $3 and r.deleted_at is null
                  and r.valid_from <= i.day and r.scenario = jsonb_build_object(
                    'regime',i.regime,'state','SP','destination','SP','operation','sale','recipient','consumer',
                    'classification',p.ncm,'origin',p.origin,'cest',p.cest,'municipality',null)
                order by r.valid_from desc limit 1
            ) rule on rule.valid_until is null or rule.valid_until > i.day
            """, [
            caller.TenantId, caller.CompanyUuid, storeId,
            ids,
            issued
        ]);
        await using var r = await batch.ExecuteReaderAsync(token);
        if (tx is null) await r.NextResultAsync(token);
        if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
        if (r.GetString(0) != "SP")
            throw new ProblemException(422, "invalid_offline_issuer", "Emitente incompatível", "Selecione uma loja de SP.");
        var catalog = new TerminalCatalogView(r.GetFieldValue<DateOnly>(1), r.GetInt32(2), r.GetInt64(3), []);
        do
        {
            if (r.IsDBNull(7) || r.IsDBNull(12)) continue;
            var policy = JsonSerializer.Deserialize(r.GetString(12), AppJsonContext.Default.TaxPolicy)!;
            if (policy.Components.Length != 3 || policy.Components.Any(c => c.Rate != 0 || c.Reduction != 0)) continue;
            string? Code(string tax) => policy.Components.SingleOrDefault(c => c.Tax == tax)?.Code;
            var icms = Code("icms");
            var pis = Code("pis");
            var cofins = Code("cofins");
            if (icms is not ("102" or "103" or "300" or "400") ||
                pis is not ['0', >= '4' and <= '9'] || cofins is not ['0', >= '4' and <= '9']) continue;
            catalog.Items.Add(r.GetGuid(4), new(r.GetString(5), r.GetString(6), r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                r.GetInt16(11), policy.Cfop!, icms, pis, cofins, 0, 0, 0));
        } while (await r.ReadAsync(token));
        return catalog;
    }
}
