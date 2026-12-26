using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private sealed record FiscalEventRow(
        Guid Id,
        string Kind,
        string Environment,
        Guid? DocumentId,
        short? Sequence,
        short Model,
        short? Series,
        int? NumberStart,
        int? NumberEnd,
        short? Year,
        string Text,
        string Status,
        string? Protocol,
        string MessagesJson,
        string? XmlPath,
        string? PdfPath,
        DateTimeOffset CreatedAt);

    private static async Task<FiscalEventRow> LoadEventRowAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and id = $2
                """);
            await using var r = await cmd.ExecuteReaderAsync([tenantId, id], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Evento fiscal");
            return ReadEventRow(r);
        }, ct);

    private static FiscalEventRow ReadEventRow(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Kind: r.GetString(1),
        Environment: r.GetString(2),
        DocumentId: r.IsDBNull(3) ? null : r.GetGuid(3),
        Sequence: r.IsDBNull(4) ? null : r.GetInt16(4),
        Model: r.GetInt16(5),
        Series: r.IsDBNull(6) ? null : r.GetInt16(6),
        NumberStart: r.IsDBNull(7) ? null : r.GetInt32(7),
        NumberEnd: r.IsDBNull(8) ? null : r.GetInt32(8),
        Year: r.IsDBNull(9) ? null : r.GetInt16(9),
        Text: r.GetString(10),
        Status: r.GetString(11),
        Protocol: r.IsDBNull(12) ? null : r.GetString(12),
        MessagesJson: r.IsDBNull(13) ? "[]" : r.GetString(13),
        XmlPath: r.IsDBNull(14) ? null : r.GetString(14),
        PdfPath: r.IsDBNull(15) ? null : r.GetString(15),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(16));

    private static JsonObject BuildEventView(FiscalEventRow e)
    {
        var obj = new JsonObject
        {
            ["id"] = e.Id.ToString(),
            ["kind"] = e.Kind,
            ["environment"] = e.Environment,
            ["status"] = e.Status,
            ["text"] = e.Text,
            ["protocol"] = e.Protocol,
            ["messages"] = NormalizeMessages(e.MessagesJson),
            ["createdAt"] = FormatInstant(e.CreatedAt)
        };
        if (e.Kind == "correction")
        {
            obj["documentId"] = e.DocumentId?.ToString();
            obj["sequence"] = e.Sequence;
        }
        else
        {
            obj["model"] = e.Model == ModelNfce ? "nfce" : "nfe";
            obj["series"] = e.Series;
            obj["start"] = e.NumberStart;
            obj["end"] = e.NumberEnd;
            obj["year"] = e.Year;
        }
        return obj;
    }
}
