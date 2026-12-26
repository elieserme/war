using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static readonly string[] ValidDocKinds = ["nfe", "nfce", "nfse"];
    private static readonly string[] ValidDocStatuses = ["pending", "authorized", "rejected", "error", "cancelling", "cancelled", "denied"];
    private static readonly string[] ValidSourceTypes = ["service_order", "sales_order"];

    private static async Task<IResult> ListDocumentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var errors = new ValidationErrors();

        string? Choice(string name, string[] allowed)
        {
            var v = ctx.Request.Query[name].ToString().Trim();
            if (v.Length == 0) return null;
            if (!allowed.Contains(v, StringComparer.Ordinal))
            {
                errors.Add(name, "Valor inválido.");
                return null;
            }
            return v;
        }

        var kind = Choice("kind", ValidDocKinds);
        var status = Choice("status", ValidDocStatuses);
        var sourceType = Choice("sourceType", ValidSourceTypes);

        Guid? sourceId = null;
        var sourceIdRaw = ctx.Request.Query["sourceId"].ToString().Trim();
        if (sourceIdRaw.Length > 0)
        {
            if (Guid.TryParse(sourceIdRaw, out var parsed))
                sourceId = parsed;
            else
                errors.Add("sourceId", "Valor inválido.");
        }

        DateTimeOffset? fromUtc = null;
        var fromRaw = ctx.Request.Query["from"].ToString().Trim();
        if (fromRaw.Length > 0)
        {
            if (DateOnly.TryParseExact(fromRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                fromUtc = StartOfSaoPauloDay(d);
            else
                errors.Add("from", "Data inválida (use AAAA-MM-DD).");
        }

        DateTimeOffset? toUtc = null;
        var toRaw = ctx.Request.Query["to"].ToString().Trim();
        if (toRaw.Length > 0)
        {
            if (DateOnly.TryParseExact(toRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                toUtc = StartOfSaoPauloDay(d.AddDays(1));
            else
                errors.Add("to", "Data inválida (use AAAA-MM-DD).");
        }

        errors.ThrowIfAny();

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new List<string> { "(tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)" };
            var args = new List<object> { caller.CompanyId };

            if (kind is not null)
            {
                args.Add(kind);
                where.Add($"kind = ${args.Count}");
            }
            if (status is not null)
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }
            if (sourceType is not null)
            {
                args.Add(sourceType);
                where.Add($"source_type = ${args.Count}");
            }
            if (sourceId.HasValue)
            {
                args.Add(sourceId.Value);
                where.Add($"source_id = ${args.Count}");
            }
            if (fromUtc.HasValue)
            {
                args.Add(fromUtc.Value);
                where.Add($"created_at >= ${args.Count}");
            }
            if (toUtc.HasValue)
            {
                args.Add(toUtc.Value);
                where.Add($"created_at < ${args.Count}");
            }

            var whereSql = string.Join(" and ", where);
            var countCmd = conn.Sql($"select count(*) from fiscal_document where {whereSql}");
            var totalCount = (long)(await countCmd.ExecuteScalarAsync([.. args], token) ?? 0L);

            args.Add(page.Size);
            var limitParam = args.Count;
            args.Add(page.Offset);
            var offsetParam = args.Count;

            var cmd = conn.Sql($"""
                select id, kind, environment, source_type, source_id, source_code, status, series, number,
                       access_key, verification_code, link_url, qr_code, consult_url, (contingency is not null),
                       customer_name, amount, messages::text, issued_at, authorized_at, cancel_reason,
                       cancelled_at, created_at, xml_path, pdf_path, cancel_requested_at
                from fiscal_document
                where {whereSql}
                order by created_at desc nulls last, id desc
                limit ${limitParam} offset ${offsetParam}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildDocumentView(ReadDocumentRow(r)));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }
}
