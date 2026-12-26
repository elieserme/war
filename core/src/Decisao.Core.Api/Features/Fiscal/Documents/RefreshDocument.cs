using System.Globalization;
using System.Text;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> RefreshDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        // Enforce the origin scope even when the certificate is absent or the invoice is final.
        var cityIbge = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select coalesce(d.request->>'issuerCityIbge', c.city_ibge_code, '3550308'),
                       coalesce(s.store_id, o.store_id), s.seller_id, o.technician_id, o.attendant_id
                from fiscal_document d
                join company c on c.company_uuid = d.company_uuid and c.deleted_at is null
                left join sales_order s on d.source_type = 'sales_order' and s.company_uuid = d.company_uuid and s.id = d.source_id
                left join service_order o on d.source_type = 'service_order' and o.company_uuid = d.company_uuid and o.id = d.source_id
                where d.tenant_id = $1 and d.company_uuid = $2 and d.id = $3 and d.deleted_at is null
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: token);
            if (!await r.ReadAsync(token) || (caller.HasStoreRestriction && r.IsDBNull(1)))
                throw ProblemException.NotFound("Documento fiscal");
            if (!r.IsDBNull(1)) caller.RequireStoreAccess(r.GetGuid(1));
            bool Assigned(int column) => !r.IsDBNull(column) && r.GetGuid(column) == caller.UserId;
            if (doc.SourceType == "sales_order" ? !caller.Can("sales.view_all") && !Assigned(2)
                : !caller.Can("service_orders.view_all") && !Assigned(3) && !Assigned(4))
                throw ProblemException.NotFound("Documento fiscal");
            return r.GetString(0);
        }, ct);

        if (doc.Status is not ("pending" or "cancelling"))
            return Results.Json(BuildDocumentView(doc), AppJsonContext.Default.JsonObject);

        var now = DateTimeOffset.UtcNow;
        var newStatus = doc.Status;
        var newMessages = doc.MessagesJson;
        string? newNumber = doc.Number;
        string? newVerification = doc.VerificationCode;
        string? newXmlPath = doc.XmlPath;
        DateTimeOffset? newAuthorizedAt = doc.AuthorizedAt;
        DateTimeOffset? newCancelledAt = doc.CancelledAt;
        DateTimeOffset? newCancelRequestedAt = doc.CancelRequestedAt;
        string? newCancelReason = doc.CancelReason;

        var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        if (cert is not null)
        {
            if (doc.Kind == "nfse" && doc.Status == "pending" && int.TryParse(cityIbge, out var ibge) && int.TryParse(doc.Number, out var numInt))
            {
                try
                {
                    var pfxBytes = Convert.FromBase64String(cert.PfxBase64);
                    var result = await nfse.ExecuteAsync(new("query", ibge, doc.Environment == "producao",
                        pfxBytes, cert.Password, numInt, doc.Series ?? "RPS"), ct);
                    if (result.Authorized)
                    {
                        newStatus = "authorized";
                        newMessages = "[]";
                        newAuthorizedAt ??= now;
                        newNumber = result.Number ?? newNumber;
                        newVerification = result.VerificationCode ?? newVerification;
                        if (!string.IsNullOrWhiteSpace(result.Xml))
                        {
                            newXmlPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{doc.Id}.xml";
                            await storage.PutAsync(newXmlPath, Encoding.UTF8.GetBytes(result.Xml), "application/xml", "private, max-age=86400", ct);
                        }
                    }
                    else if (result.Messages.Length > 0)
                        newMessages = MakeMessagesArray(result.Messages.Select(m => (m.Code, m.Message, (string?)null)).ToArray()).ToJsonString();
                }
                catch (ProblemException ex) when (ex.Status == 503)
                {
                    // Keep pending and schedule next check
                    newMessages = MakeMessagesArray(("REFRESH_PENDING", ex.Message, null)).ToJsonString();
                }
            }
            else if (doc.Kind is "nfe" or "nfce" && doc.Status == "pending" && doc.AccessKey is { Length: 44 } key)
            {
                try
                {
                    var result = await worker.QueryInvoiceAsync(new WorkerInvoiceQuery(
                        key, doc.Environment == "producao", cert.PfxBase64, cert.Password), ct);
                    if (result.Authorized && result.AccessKey == key && !string.IsNullOrWhiteSpace(result.Protocol))
                    {
                        newStatus = "authorized";
                        newVerification = result.Protocol;
                        newAuthorizedAt ??= now;
                    }
                    newMessages = MakeMessagesArray((result.StatusCode.ToString(CultureInfo.InvariantCulture),
                        result.Reason, null)).ToJsonString();
                }
                catch (ProblemException ex) when (ex.Status == 503)
                {
                    newMessages = MakeMessagesArray(("REFRESH_PENDING", ex.Message, null)).ToJsonString();
                }
            }
        }

        var originTs = doc.CancelRequestedAt ?? doc.CreatedAt ?? now;
        if (newStatus is "pending" or "cancelling" && now - originTs > TimeSpan.FromHours(24))
        {
            newMessages = MakeMessagesArray(("timeout", "Sem resposta da SEFAZ ou da prefeitura em 24 horas.", null)).ToJsonString();
            if (newStatus == "cancelling")
            {
                newStatus = "authorized";
                newCancelRequestedAt = null;
                newCancelReason = null;
            }
            // A timeout is not a rejection. Releasing the source here could issue the same invoice twice.
        }

        DateTimeOffset? nextCheckAt = newStatus is "pending" or "cancelling"
            ? (now - originTs > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30))
            : null;

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await tx.Sql("""
            update fiscal_document
            set status = $1,
                number = $2,
                verification_code = $3,
                xml_path = $4,
                authorized_at = $5,
                cancelled_at = $6,
                cancel_requested_at = $7,
                cancel_reason = $8,
                messages = $9::jsonb,
                next_check_at = $10,
                updated_at = $11,
                updated_by = $12
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $13 and deleted_at is null)
              and id = $14 and status = $15 and deleted_at is null
            """).ExecuteAsync([
            newStatus,
            newNumber,
            newVerification,
            newXmlPath,
            newAuthorizedAt.HasValue ? (object)newAuthorizedAt.Value : DBNull.Value,
            newCancelledAt.HasValue ? (object)newCancelledAt.Value : DBNull.Value,
            newCancelRequestedAt.HasValue ? (object)newCancelRequestedAt.Value : DBNull.Value,
            newCancelReason,
            PgSql.Typed(NpgsqlDbType.Jsonb, newMessages),
            nextCheckAt.HasValue ? (object)nextCheckAt.Value : DBNull.Value,
            tx.Now,
            caller.UserId,
            caller.CompanyId,
            id, doc.Status
        ], ct);
        await tx.CommitAsync(ct);

        var updated = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildDocumentView(updated), AppJsonContext.Default.JsonObject);
    }
}
