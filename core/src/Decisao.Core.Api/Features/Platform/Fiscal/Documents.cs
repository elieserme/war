using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static readonly HashSet<string> ValidFiscalStatuses = new(StringComparer.Ordinal)
    {
        "pending", "authorized", "rejected", "error", "cancelling", "cancelled"
    };

    private static async Task<IResult> ListFiscalDocumentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = ctx.Request.Query["companyId"].ToString().Trim();
        var invoiceIdRaw = ctx.Request.Query["invoiceId"].ToString().Trim();

        if (!string.IsNullOrEmpty(status) && !ValidFiscalStatuses.Contains(status))
            throw ProblemException.Invalid("status", "Valor inválido.");

        Guid? invoiceId = null;
        if (!string.IsNullOrEmpty(invoiceIdRaw))
        {
            if (!Guid.TryParse(invoiceIdRaw, out var parsed))
                throw ProblemException.Invalid("invoiceId", "UUID inválido.");
            invoiceId = parsed;
        }

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(DocumentValidator.NormalizeCnpj(companyId));
                where.Add($"company_id = ${args.Count}");
            }
            if (invoiceId.HasValue)
            {
                args.Add(invoiceId.Value);
                where.Add($"invoice_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from platform_fiscal_document {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select id, company_id, invoice_id, invoice_number, kind, environment, status, series, number,
                       access_key, verification_code, link_url, customer_name, amount, messages::text,
                       issued_at, authorized_at, cancel_reason, cancelled_at, created_at
                from platform_fiscal_document
                {whereSql}
                order by created_at desc, id desc
                limit ${lim} offset ${off}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)PlatformFiscalLogic.ReadDocumentView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetFiscalDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync((conn, tok) => PlatformFiscalLogic.LoadDocumentViewAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> CancelFiscalDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = (PlatformShared.GetString(body, "reason") ?? string.Empty).Trim();
        var code = (PlatformShared.GetString(body, "code") ?? string.Empty).Trim();

        var errors = new ValidationErrors();
        var reasonLen = reason.EnumerateRunes().Count();
        if (reasonLen is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");
        if (code.EnumerateRunes().Count() > 10)
            errors.Add("code", "Até 10 caracteres.");
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status, invoice_id from platform_fiscal_document where id = $1 for update", tx);

            string status;
            Guid invoiceId;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Documento fiscal não encontrado.");
                status = r.GetString(0);
                invoiceId = r.GetGuid(1);
            }

            if (status != "authorized")
                throw ProblemException.Conflict("invalid_status", "Somente uma nota autorizada pode ser cancelada.");

            var upd = conn.Sql("""
                update platform_fiscal_document
                set status = 'cancelled',
                    cancel_reason = $1,
                    cancel_requested_at = $2,
                    cancelled_at = $2,
                    next_check_at = null,
                    updated_at = $2,
                    updated_by = $3
                where id = $4
                """, tx);
            await upd.ExecuteAsync([reason, now, caller.AccountId, id], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.invoice_nfse_cancelled", "invoice", invoiceId.ToString(),
                new JsonObject { ["document"] = id.ToString(), ["reason"] = reason }, now, tok);
            return true;
        }, ct);

        var view = await db.ReadGlobalAsync((conn, tok) => PlatformFiscalLogic.LoadDocumentViewAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> RefreshFiscalDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await PlatformFiscalLogic.RefreshDocumentAsync(db, sealer, storage, nfse, caller, id, ct);
        return PlatformShared.JsonOk(view);
    }
}
