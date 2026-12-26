using System.Globalization;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    internal sealed record GoodsIssue(Guid Id, string SaleCode, string Environment, NfeBuildContext BuildContext,
        string AccessKey, string Xml, string? CscId, string? CscToken);

    // Generate the exact key once, before commit. Only the worker receives certificate and CSC material.
    internal static async Task<GoodsIssue> ReserveGoodsAsync(
        DbWriteTx tx, CallerContext caller, string sourceType, Guid sourceId, string code,
        NfeBuildContext context, EmitFiscalRequest request, CancellationToken ct,
        string? cscId = null, string? cscToken = null)
    {
        var (key, xml) = LocalNfseService.BuildNfe400EnviXml(context);
        var environment = context.Production ? "producao" : "homologacao";
        var id = await ReserveInvoiceAsync(tx, caller, context.Model == 65 ? "nfce" : "nfe",
            environment, sourceType, sourceId, code, context.Series.ToString(CultureInfo.InvariantCulture),
            context.Number, key, context.CustomerName, context.TotalAmount, request, ct);
        return new GoodsIssue(id, code, environment, context, key, xml, cscId, cscToken);
    }

    // uq_fiscal_document_source arbitrates simultaneous attempts across API instances.
    // A failed reservation rolls the number back with it. Never dispatch before commit.
    private static async Task<Guid> ReserveInvoiceAsync(
        DbWriteTx tx, CallerContext caller, string kind, string environment, string sourceType,
        Guid sourceId, string code, string series, int number, string? key, string? customer,
        decimal amount, EmitFiscalRequest request, CancellationToken ct, int? issuerCityIbge = null)
    {
        var id = Guid.CreateVersion7();
        var cmd = tx.Sql("""
            insert into fiscal_document (
                tenant_id, company_uuid, id, kind, environment, source_type, source_id, source_code,
                status, series, number, access_key, customer_name, amount, request, issued_at,
                created_at, created_by, updated_at, updated_by)
            values ($1, $2, $3, $4, $5, $6, $7, $8, 'pending', $9, $10, $11, $12, $13, $14, $15, $15, $16, $15, $16)
            on conflict (company_uuid, source_type, source_id, kind)
                where status in ('pending', 'authorized', 'cancelling') do nothing
            returning id
            """);
        var json = JsonSerializer.Serialize(request, AppJsonContext.Default.EmitFiscalRequest);
        if (issuerCityIbge.HasValue)
        {
            // Recovery must query the issuing municipality even if the company moves.
            var payload = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            payload["issuerCityIbge"] = issuerCityIbge.Value;
            json = payload.ToJsonString();
        }
        var result = await cmd.ExecuteScalarAsync([
            caller.TenantId, caller.CompanyUuid, id, kind, environment, sourceType, sourceId, code,
            series, number.ToString(CultureInfo.InvariantCulture), key, customer, amount,
            PgSql.Typed(NpgsqlDbType.Jsonb, json), tx.Now, caller.UserId
        ], ct);
        if (result is not Guid)
            throw ProblemException.Conflict("fiscal_document_exists", "Já existe uma nota ativa para esta operação.");
        return id;
    }

    // A concurrent provider lookup may have confirmed the note first. Never regress a final status.
    private static async Task<IResult> FinishInvoiceAsync(
        DbSession db, CallerContext caller, Guid id, string status, string? number, string? verification,
        string messages, string? xmlPath, string? pdfPath, CancellationToken ct)
    {
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            await tx.Sql("""
                update fiscal_document
                set status = $4, number = coalesce($5, number), verification_code = $6,
                    messages = $7, xml_path = $8, pdf_path = $9,
                    authorized_at = case when $4 = 'authorized' then coalesce(authorized_at, $10) else null end,
                    updated_at = $10, updated_by = $11, next_check_at = null
                where tenant_id = $1 and company_uuid = $2 and id = $3
                  and deleted_at is null
                  and (status = 'pending' or (status = 'authorized' and $4 = 'authorized' and xml_path is null and $8::text is not null))
                """).ExecuteAsync([
                    caller.TenantId, caller.CompanyUuid, id, status, number, verification,
                    PgSql.Typed(NpgsqlDbType.Jsonb, messages), xmlPath, pdfPath, tx.Now, caller.UserId
                ], ct);
            await tx.CommitAsync(ct);
        }

        var document = await FiscalParityEndpoints.LoadEmissionResultAsync(db, caller.CompanyId, id, ct);
        return Results.Json(document, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status202Accepted);
    }
}
