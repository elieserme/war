using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> GetDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        var view = await BuildFullDocumentViewAsync(db, caller.CompanyId, doc, ct);
        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }

    private sealed record FiscalDocRow(
        Guid Id,
        string Kind,
        string Environment,
        string SourceType,
        Guid SourceId,
        string SourceCode,
        string Status,
        string? Series,
        string? Number,
        string? AccessKey,
        string? VerificationCode,
        string? LinkUrl,
        string? QrCode,
        string? ConsultUrl,
        bool Contingency,
        string? CustomerName,
        decimal Amount,
        string MessagesJson,
        DateTimeOffset? IssuedAt,
        DateTimeOffset? AuthorizedAt,
        string? CancelReason,
        DateTimeOffset? CancelledAt,
        DateTimeOffset? CreatedAt,
        string? XmlPath,
        string? PdfPath,
        DateTimeOffset? CancelRequestedAt);

    private static async Task<FiscalDocRow> LoadDocumentRowAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, kind, environment, source_type, source_id, source_code, status, series, number,
                       access_key, verification_code, link_url, qr_code, consult_url, (contingency is not null),
                       customer_name, amount, messages::text, issued_at, authorized_at, cancel_reason,
                       cancelled_at, created_at, xml_path, pdf_path, cancel_requested_at
                from fiscal_document
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and id = $2
                """);
            await using var r = await cmd.ExecuteReaderAsync([tenantId, id], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return ReadDocumentRow(r);
        }, ct);

    private static FiscalDocRow ReadDocumentRow(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Kind: r.GetString(1),
        Environment: r.GetString(2),
        SourceType: r.GetString(3),
        SourceId: r.GetGuid(4),
        SourceCode: r.GetString(5),
        Status: r.GetString(6),
        Series: r.IsDBNull(7) ? null : r.GetString(7),
        Number: r.IsDBNull(8) ? null : r.GetString(8),
        AccessKey: r.IsDBNull(9) ? null : r.GetString(9),
        VerificationCode: r.IsDBNull(10) ? null : r.GetString(10),
        LinkUrl: r.IsDBNull(11) ? null : r.GetString(11),
        QrCode: r.IsDBNull(12) ? null : r.GetString(12),
        ConsultUrl: r.IsDBNull(13) ? null : r.GetString(13),
        Contingency: r.GetBoolean(14),
        CustomerName: r.IsDBNull(15) ? null : r.GetString(15),
        Amount: r.GetDecimal(16),
        MessagesJson: r.IsDBNull(17) ? "[]" : r.GetString(17),
        IssuedAt: r.IsDBNull(18) ? null : r.GetFieldValue<DateTimeOffset>(18),
        AuthorizedAt: r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19),
        CancelReason: r.IsDBNull(20) ? null : r.GetString(20),
        CancelledAt: r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21),
        CreatedAt: r.IsDBNull(22) ? null : r.GetFieldValue<DateTimeOffset>(22),
        XmlPath: r.IsDBNull(23) ? null : r.GetString(23),
        PdfPath: r.IsDBNull(24) ? null : r.GetString(24),
        CancelRequestedAt: r.IsDBNull(25) ? null : r.GetFieldValue<DateTimeOffset>(25));

    private static JsonObject BuildDocumentView(FiscalDocRow d) => new()
    {
        ["id"] = d.Id.ToString(),
        ["kind"] = d.Kind,
        ["environment"] = d.Environment,
        ["sourceType"] = d.SourceType,
        ["sourceId"] = d.SourceId.ToString(),
        ["sourceCode"] = d.SourceCode,
        ["status"] = d.Status,
        ["series"] = d.Series,
        ["number"] = d.Number,
        ["accessKey"] = d.AccessKey,
        ["verificationCode"] = d.VerificationCode,
        ["linkUrl"] = d.LinkUrl,
        ["qrCode"] = d.QrCode,
        ["consultUrl"] = d.ConsultUrl,
        ["contingency"] = d.Contingency,
        ["customerName"] = d.CustomerName,
        ["amount"] = FormatMoney2(d.Amount),
        ["messages"] = NormalizeMessages(d.MessagesJson),
        ["issuedAt"] = FormatInstantNullable(d.IssuedAt),
        ["authorizedAt"] = FormatInstantNullable(d.AuthorizedAt),
        ["cancelReason"] = d.CancelReason,
        ["cancelledAt"] = FormatInstantNullable(d.CancelledAt),
        ["createdAt"] = FormatInstantNullable(d.CreatedAt)
    };

    private static async Task<JsonObject> BuildFullDocumentViewAsync(DbSession db, string tenantId, FiscalDocRow doc, CancellationToken ct)
    {
        var view = BuildDocumentView(doc);
        if (doc.Kind != "nfe")
            return view;

        var corrections = await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and document_id = $2
                order by created_at asc, id asc
                """);
            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([tenantId, doc.Id], cancellationToken: token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildEventView(ReadEventRow(r)));
            return arr;
        }, ct);

        view["corrections"] = corrections;
        return view;
    }
}
