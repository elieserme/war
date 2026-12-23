using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record TaxScenario(string Regime, string State, string Destination, string Operation, string Recipient,
    string Classification, int? Origin, string? Cest, string? Municipality);
public sealed record TaxComponent(string Tax, string Code, string? TaxClass,
    [property: JsonRequired] decimal Rate, [property: JsonRequired] decimal Reduction,
    bool IncludeFreight, bool? IncludeOther);
public sealed record TaxPolicy(TaxScenario Scenario, DateOnly ValidFrom, DateOnly? ValidUntil, string Reference,
    string? Cfop, TaxComponent[] Components);
public sealed record TaxRuleView(Guid Id, int Version, TaxPolicy Policy);

internal static class FiscalTaxRules
{
    internal static async Task<IResult> ListAsync(Guid storeId, HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var rules = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select r.id, r.version, r.policy
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join fiscal_tax_rule r on (r.tenant_id,r.company_uuid,r.store_id) = (i.tenant_id,i.company_uuid,i.id)
                    and r.deleted_at is null
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                    and s.deleted_at is null and i.deleted_at is null
                order by r.valid_from desc, r.id
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) throw ProblemException.NotFound();
            var rows = new List<TaxRuleView>();
            do
            {
                if (!reader.IsDBNull(0))
                    rows.Add(new(reader.GetGuid(0), reader.GetInt32(1),
                        JsonSerializer.Deserialize(reader.GetString(2), AppJsonContext.Default.TaxPolicy)!));
            } while (await reader.ReadAsync(token));
            return rows.ToArray();
        }, ct);
        return TypedResults.Ok(rules);
    }

    internal static async Task<IResult> PublishAsync(Guid storeId, TaxPolicy policy, int? expectedVersion,
        HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        await using var tx = await db.BeginWriteAsync(caller, ct);
        // Serialize first publications too, before there is a version row to lock.
        await using var issuer = tx.CreateCommand("""
            select i.state, i.regime from fiscal_issuer i
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
              and i.deleted_at is null and s.deleted_at is null
            for update of s, i
            """);
        EstablishmentProfile.BindStore(issuer, caller, storeId);
        await using (var r = await issuer.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            if (!Valid(policy, r.GetString(0), r.GetString(1)))
                throw new ProblemException(422, "invalid_tax_rule", "Regra inválida", "Confira o cenário, a vigência e os tributos.");
        }

        var scenario = JsonSerializer.Serialize(policy.Scenario, AppJsonContext.Default.TaxScenario);
        await using var latest = tx.CreateCommand("""
            select version, valid_from, valid_until from fiscal_tax_rule
            where tenant_id = $1 and company_uuid = $2 and store_id = $3 and scenario = $4 and deleted_at is null
            order by version desc limit 1
            """);
        EstablishmentProfile.BindStore(latest, caller, storeId);
        latest.Parameters.AddWithValue(NpgsqlDbType.Jsonb, scenario);
        int version;
        await using (var r = await latest.ExecuteReaderAsync(ct))
        {
            var exists = await r.ReadAsync(ct);
            version = exists ? r.GetInt32(0) : 0;
            if (expectedVersion.HasValue && version != expectedVersion)
                throw ProblemException.Conflict("stale_tax_rule", "Recarregue a última versão da regra.");
            if (exists && (policy.ValidFrom <= r.GetFieldValue<DateOnly>(1) ||
                !r.IsDBNull(2) && policy.ValidFrom < r.GetFieldValue<DateOnly>(2)))
                throw ProblemException.Conflict("tax_period_conflict", "A vigência conflita com uma versão publicada.");
        }
        var rule = new TaxRuleView(Guid.CreateVersion7(), version + 1, policy);
        await using var insert = tx.CreateCommand("""
            insert into fiscal_tax_rule (tenant_id,company_uuid,store_id,id,scenario,version,valid_from,valid_until,policy)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9)
            """);
        EstablishmentProfile.BindStore(insert, caller, storeId);
        insert.Parameters.AddWithValue(rule.Id);
        insert.Parameters.AddWithValue(NpgsqlDbType.Jsonb, scenario);
        insert.Parameters.AddWithValue(rule.Version);
        insert.Parameters.AddWithValue(policy.ValidFrom);
        insert.Parameters.AddWithValue(NpgsqlDbType.Date, (object?)policy.ValidUntil ?? DBNull.Value);
        insert.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(policy, AppJsonContext.Default.TaxPolicy));
        await insert.ExecuteNonQueryAsync(ct);
        await tx.AuditAsync("FiscalTaxRule", rule.Id, AuditRevType.Create,
            JsonSerializer.Serialize(rule, AppJsonContext.Default.TaxRuleView), ct);
        await tx.CommitAsync(ct);
        return TypedResults.Json(rule, AppJsonContext.Default.TaxRuleView, statusCode: 201);
    }

    private static bool Digits(string? text, int length) => text?.Length == length && text.All(char.IsAsciiDigit);

    private static bool Valid(TaxPolicy p, string state, string regime)
    {
        var s = p.Scenario;
        if (s is null || s.State != state || s.Regime != regime || s.Destination is not { Length: 2 } ||
            s.Destination != s.Destination.ToUpperInvariant() || LocalNfseService.TryUfCode(s.Destination) is null ||
            s.Recipient is not ("consumer" or "taxpayer" or "exempt") ||
            p.ValidFrom == default || p.ValidUntil <= p.ValidFrom || string.IsNullOrWhiteSpace(p.Reference) ||
            p.Reference.Length > 500 || p.Components is not { Length: >= 1 and <= 8 }) return false;
        var service = s.Operation == "service";
        if (service)
        {
            if (s.Recipient == "exempt" || !Digits(s.Municipality, 7) || s.Origin != null || s.Cest != null ||
                p.Cfop != null || string.IsNullOrWhiteSpace(s.Classification) || s.Classification.Length > 32) return false;
        }
        else if (s.Operation != "sale" || s.Municipality != null || !Digits(s.Classification, 8) ||
            s.Origin is not (>= 0 and <= 8) || s.Cest != null && !Digits(s.Cest, 7) ||
            !Digits(p.Cfop, 4) || p.Cfop![0] != (state == s.Destination ? '5' : '6')) return false;

        var taxes = new HashSet<string>();
        foreach (var c in p.Components)
        {
            if (c is null || !taxes.Add(c.Tax) || c.Rate is < 0 or > 100 || c.Reduction is < 0 or > 100 ||
                decimal.Round(c.Rate, 6) != c.Rate || decimal.Round(c.Reduction, 6) != c.Reduction ||
                service && c.IncludeFreight || string.IsNullOrWhiteSpace(c.Code) || c.Code.Length > 20) return false;
            if (c.Tax is "ibs_state" or "ibs_city" or "cbs")
            {
                if (!Digits(c.Code, 3) || !Digits(c.TaxClass, 6)) return false;
            }
            else if (c.TaxClass != null || !(c.Tax switch
            {
                "icms" => !service && Digits(c.Code, 3),
                "ipi" => !service && Digits(c.Code, 2),
                "pis" or "cofins" => Digits(c.Code, 2),
                "iss" => service,
                _ => false
            })) return false;
        }
        return true;
    }
}
