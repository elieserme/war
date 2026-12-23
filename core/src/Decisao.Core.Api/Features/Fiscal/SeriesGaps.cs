using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record SeriesGap(int Number, Guid? DocumentId, int? Year, string Status, Guid? InvalidationId);
public sealed record SeriesGapPage(Guid Id, int Series, Guid? TerminalId, int LastNumber, SeriesGap[] Items, int? Next);

internal static class SeriesGaps
{
    private const int Window = 1000;

    internal static async Task<IResult> ReadAsync(Guid storeId, Guid id, string? after, HttpContext ctx,
        DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        if (!int.TryParse(after ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out var cursor) ||
            cursor is < 0 or > 999999999)
            throw new ProblemException(422, "invalid_cursor", "Cursor inválido", "Informe um número de 0 a 999999999.");

        var page = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            // Read the counter and receipts in one snapshot, even when a late receipt fills a gap.
            await using var cmd = new NpgsqlCommand("""
                select f.series, f.terminal_id, f.last_number, n.number
                from fiscal_series f
                join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (f.tenant_id,f.company_uuid,f.store_id)
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join nfce_contingency n on (n.tenant_id,n.company_uuid,n.store_id,n.series_id) =
                    (f.tenant_id,f.company_uuid,f.store_id,f.id)
                    and n.number > $5 and n.number <= $6 and n.deleted_at is null
                where f.tenant_id = $1 and f.company_uuid = $2 and f.store_id = $3 and f.id = $4
                  and f.model = 65 and f.environment = 'homologation'
                  and f.deleted_at is null and i.deleted_at is null and s.deleted_at is null
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(cursor);
            cmd.Parameters.AddWithValue(cursor + Window);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            var series = r.GetInt32(0);
            Guid? terminal = r.IsDBNull(1) ? null : r.GetGuid(1);
            var last = r.GetInt32(2);
            var received = new HashSet<int>();
            do
            {
                if (!r.IsDBNull(3)) received.Add(r.GetInt32(3));
            } while (await r.ReadAsync(token));

            // The cursor tracks numbers scanned, not gaps returned. A full window can have no gaps.
            var end = Math.Min(last, cursor + Window);
            var gaps = new List<SeriesGap>();
            for (var number = cursor + 1; number <= end; number++)
                if (!received.Contains(number))
                    gaps.Add(new(number, null, null, terminal.HasValue ? "awaiting_terminal" : "missing", null));
            return new SeriesGapPage(id, series, terminal, last, [.. gaps], end < last ? end : null);
        }, ct);
        return TypedResults.Ok(page);
    }
}
