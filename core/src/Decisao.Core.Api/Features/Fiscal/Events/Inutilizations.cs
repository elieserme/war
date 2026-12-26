using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> ListInutilizationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cnt = conn.Sql("select count(*) from fiscal_event where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and kind = 'inutilization'");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid], token) ?? 0L);

            var cmd = conn.Sql("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and kind = 'inutilization'
                order by created_at desc, id desc
                limit $2 offset $3
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, page.Size, page.Offset], cancellationToken: token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildEventView(ReadEventRow(r)));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> CreateInutilizationAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var errors = new ValidationErrors();
        var series = GetLong(body, "series");
        if (series is < 0 or > 999)
            errors.Add("series", "A série vai de 0 a 999.");

        var start = GetLong(body, "start") ?? GetLong(body, "numberStart");
        var end = GetLong(body, "end") ?? GetLong(body, "numberEnd");

        if (start is not >= 1)
            errors.Add("start", "Informe o primeiro número (a partir de 1).");
        if (end is not >= 1)
            errors.Add("end", "Informe o último número.");
        else if (start is { } first && end < first)
            errors.Add("end", "O último número não pode ser menor que o primeiro.");
        else if (start is { } low && end - low >= 1000)
            errors.Add("end", "No máximo 1000 números de uma vez.");

        var reason = (GetString(body, "reason") ?? string.Empty).Trim();
        if (RuneLength(reason) is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");

        if (start > int.MaxValue || end > int.MaxValue)
            errors.Add("end", "Número grande demais.");

        var modelRaw = GetString(body, "model");
        var modelNum = GetLong(body, "model");
        string kind;
        if (modelNum is 55)
            kind = "nfe";
        else if (modelNum is 65)
            kind = "nfce";
        else
            kind = string.IsNullOrWhiteSpace(modelRaw) ? "nfe" : modelRaw.Trim().ToLowerInvariant();

        if (kind is not ("nfe" or "nfce"))
            errors.Add("model", "Use nfe ou nfce.");

        errors.ThrowIfAny();

        var ev = await InutilizeNumbersAsync(
            db, sealer, storage, worker, caller,
            kind: kind,
            environmentOverride: null,
            seriesOverride: (short?)series,
            start: (int)start!.Value,
            end: (int)end!.Value,
            reason: reason,
            ct: ct);

        var view = BuildEventView(ev);
        ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal-events/{ev.Id}";
        return Results.Json(view, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }
}
