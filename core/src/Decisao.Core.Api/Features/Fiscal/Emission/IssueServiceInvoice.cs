using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    private static async Task<IResult> EmitNfseAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        req ??= new EmitFiscalRequest();
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        nfse.RequireConfigured();
        var pfxBytes = Convert.FromBase64String(cert.PfxBase64);

        var data = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select so.code, so.status, so.subtotal_services, so.total, so.reported_issue,
                       p.name, p.document,
                       c.legal_name, c.municipal_registration, c.city_ibge_code,
                       exists (select 1 from fiscal_document d
                               where d.tenant_id = $1 and d.company_uuid = $2 and d.source_type = 'service_order'
                                 and d.source_id = so.id and d.kind = 'nfse'
                                 and d.status in ('pending', 'authorized', 'cancelling')),
                       coalesce(fs.nfse_environment, 'homologacao'),
                       fs.nfse_municipal_code, fs.nfse_national_code, coalesce(fs.nfse_iss_rate, 2.00),
                       so.store_id, so.technician_id, so.attendant_id
                from active_service_order so
                join active_partner p on p.company_uuid = so.company_uuid and p.id = so.customer_id
                join company c on c.company_uuid = so.company_uuid
                left join fiscal_settings fs on fs.company_uuid = so.company_uuid
                where so.tenant_id = $1 and so.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and so.id = $3
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Ordem de serviço");

            caller.RequireStoreAccess(r.GetGuid(15));
            if (!caller.Can("service_orders.view_all") &&
                (r.IsDBNull(16) || r.GetGuid(16) != caller.UserId) &&
                (r.IsDBNull(17) || r.GetGuid(17) != caller.UserId))
                throw ProblemException.NotFound("Ordem de serviço");
            return (
                Code: r.GetString(0),
                Status: r.GetString(1),
                SubtotalServices: r.GetDecimal(2),
                Total: r.GetDecimal(3),
                ReportedIssue: r.GetString(4),
                CustomerName: r.GetString(5),
                CustomerDoc: r.IsDBNull(6) ? string.Empty : r.GetString(6),
                EmitterLegalName: r.GetString(7),
                EmitterIm: r.IsDBNull(8) ? string.Empty : r.GetString(8),
                CityIbge: r.IsDBNull(9) ? "3550308" : r.GetString(9),
                AlreadyIssued: r.GetBoolean(10),
                Environment: r.GetString(11),
                MunicipalCode: r.IsDBNull(12) ? null : r.GetString(12),
                NationalCode: r.IsDBNull(13) ? null : r.GetString(13),
                IssRate: r.GetDecimal(14));
        }, ct);

        if (data.Status == "cancelled")
            throw ProblemException.Conflict("service_order_cancelled", "Não é possível emitir NFS-e para uma ordem de serviço cancelada.");

        var env = string.IsNullOrWhiteSpace(req.Environment) ? data.Environment : req.Environment;
        if (env is not ("homologacao" or "producao"))
            throw ProblemException.Invalid("environment", "Ambiente deve ser 'homologacao' ou 'producao'.");

        var amount = data.SubtotalServices > 0 ? data.SubtotalServices : data.Total;
        var serviceDesc = string.IsNullOrWhiteSpace(req.ServiceDescription)
            ? $"Prestação de serviços referente à OS {data.Code}: {data.ReportedIssue}"
            : req.ServiceDescription.Trim();
        var serviceCode = req.ServiceCode ?? data.MunicipalCode ?? data.NationalCode ?? "14.01";
        var issRate = req.IssRate ?? data.IssRate;
        var ibge = int.TryParse(data.CityIbge, out var parsedIbge) ? parsedIbge : 3550308;

        // Match uq_fiscal_document_source before consuming another RPS on a client retry.
        if (data.AlreadyIssued)
            throw ProblemException.Conflict("fiscal_document_exists", "A ordem de serviço já tem uma NFS-e ativa.");

        Guid docId;
        int rpsNumber;
        await using (var seqTx = await db.BeginWriteAsync(caller, ct))
        {
            // Companies can predate this sequence. Create and advance it in one statement
            // so two first-time issuers cannot reserve the same RPS.
            var reserve = seqTx.Sql("""
                insert into document_sequence (tenant_id, company_uuid, key, prefix, padding, next_value)
                values ($1, $2, 'nfse_rps', 'RPS-', 6, 2)
                on conflict (company_uuid, key) do update
                set next_value = document_sequence.next_value + 1
                where document_sequence.tenant_id = $1 and document_sequence.deleted_at is null
                returning (next_value - 1)::integer
                """);
            var number = await reserve.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid], ct);
            rpsNumber = (int)(number ?? throw ProblemException.Internal());
            docId = await ReserveInvoiceAsync(seqTx, caller, "nfse", env, "service_order", id,
                data.Code, "RPS", rpsNumber, null, data.CustomerName, amount, req, ct, ibge);
            await seqTx.CommitAsync(ct);
        }

        var emission = await nfse.EmitMunicipalNfseAsync(
            ibgeCode: ibge,
            production: env == "producao",
            pfxBytes: pfxBytes,
            pfxPassword: cert.Password,
            rpsNumber: rpsNumber,
            rpsSeries: "RPS",
            providerCnpj: caller.CompanyId,
            providerIm: data.EmitterIm,
            customerDocument: data.CustomerDoc,
            customerName: data.CustomerName,
            serviceCode: serviceCode,
            serviceDescription: serviceDesc,
            amount: amount,
            issRate: issRate,
            ct: ct);

        var docStatus = emission.Authorized ? "authorized" : emission.Pending ? "pending" : "error";
        var messagesJson = JsonSerializer.Serialize(emission.Messages, AppJsonContext.Default.MunicipalMessageArray);
        if (docStatus == "pending")
            return await FinishInvoiceAsync(db, caller, docId, docStatus, null, null, messagesJson, null, null, ct);

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(emission.Xml))
        {
            xmlPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{docId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(emission.Xml), "application/xml", "private, max-age=31536000", ct);
        }

        var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
            Number: emission.Number ?? rpsNumber.ToString(CultureInfo.InvariantCulture),
            ProviderName: data.EmitterLegalName,
            ProviderCnpj: caller.CompanyId,
            CustomerName: data.CustomerName,
            ServiceDescription: serviceDesc,
            Amount: amount), ct);
        var pdfPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{docId}.pdf";
        await storage.PutAsync(pdfPath, pdfBytes, "application/pdf", "private, max-age=31536000", ct);

        return await FinishInvoiceAsync(db, caller, docId, docStatus, emission.Authorized ? emission.Number : null,
            emission.VerificationCode, messagesJson, xmlPath, pdfPath, ct);
    }
}
