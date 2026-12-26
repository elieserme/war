using System.ComponentModel.DataAnnotations;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public sealed record UpsertPlanRequest(
    [property: Required, StringLength(50)] string Code,
    [property: Required, StringLength(100)] string Name,
    [property: StringLength(500)] string? Description,
    [property: Range(0, 9999999)] decimal Price,
    int? MaxUsers,
    int? MaxStores,
    int? MaxFiscalDocuments,
    bool Active = true,
    bool Public = true,
    bool IsDefault = false,
    int SortOrder = 0);

public static partial class PlatformEndpoints
{
    private static async Task ValidatePlanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id,
        UpsertPlanRequest req, CancellationToken ct)
    {
        var code = req.Code?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(code) || code.Length > 50 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw ProblemException.Invalid("code", "Código de plano inválido.");
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 100)
            throw ProblemException.Invalid("name", "Informe o nome do plano.");
        if (req.Price is < 0 or > 9999999 || decimal.Round(req.Price, 2) != req.Price)
            throw ProblemException.Invalid("price", "Preço inválido.");
        if (req.MaxUsers is < 1) throw ProblemException.Invalid("maxUsers", "Informe um limite positivo.");
        if (req.MaxStores is < 1) throw ProblemException.Invalid("maxStores", "Informe um limite positivo.");
        if (req.MaxFiscalDocuments is < 1) throw ProblemException.Invalid("maxFiscalDocuments", "Informe um limite positivo.");
        if (req.IsDefault && (!req.Active || !req.Public))
            throw ProblemException.Invalid("isDefault", "O plano padrão precisa estar ativo e público.");

        // Serialize default plan changes while allowing concurrent catalog reads.
        await conn.Sql("lock table public.plan in share row exclusive mode", tx).ExecuteAsync([], ct);
        var check = conn.Sql("""
            select exists(select 1 from public.plan where code = $1 and id <> $2),
                   exists(select 1 from public.plan where id = $2 and is_default)
            """, tx);
        await using (var row = await check.ExecuteReaderAsync([code, id], cancellationToken: ct))
        {
            await row.ReadAsync(ct);
            if (row.GetBoolean(0)) throw ProblemException.Conflict("duplicate", "Código de plano já cadastrado.");
            if (row.GetBoolean(1) && !req.IsDefault)
                throw ProblemException.Invalid("isDefault", "Defina outro plano como padrão primeiro.");
        }
        if (!req.IsDefault) return;
        var reset = conn.Sql("""
            update public.plan set is_default = false, updated_at = now() where is_default and id <> $1
            """, tx);
        await reset.ExecuteAsync([id], ct);
    }
}
