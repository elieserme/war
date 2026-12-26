using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformFiscalLogic
{
    // Lock the invoice while deciding whether to issue a document so concurrent requests see the same local state.
    public static async Task<JsonObject> IssueInvoiceNfseAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        PlatformCaller caller,
        Guid invoiceId,
        CancellationToken ct)
    {
        var docId = Guid.CreateVersion7();

        var emissionData = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var invCmd = conn.Sql("""
                select i.id, i.number, i.company_id, i.company_name, i.status, i.total, i.paid_amount,
                       i.period_start, i.period_end, i.paid_at, coalesce(p.name, ''),
                       c.legal_name, c.email, c.phone, c.municipal_registration,
                       c.city_ibge_code, c.zip_code, c.street, c.number, c.complement, c.district
                from invoice i
                left join plan p on p.id = i.plan_id
                left join company c on c.id = i.company_id
                where i.id = $1
                for update of i
                """, tx);

            long invNumber;
            string companyId, companyName, status, planName;
            decimal paid;
            DateTimeOffset periodStart, periodEnd;
            string? legalName;

            await using (var r = await invCmd.ExecuteReaderAsync([invoiceId], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                invNumber = r.GetInt64(1);
                companyId = r.GetString(2);
                companyName = r.GetString(3);
                status = r.GetString(4);
                var total = r.GetDecimal(5);
                paid = r.IsDBNull(6) ? total : r.GetDecimal(6);
                periodStart = r.GetFieldValue<DateTimeOffset>(7);
                periodEnd = r.GetFieldValue<DateTimeOffset>(8);
                planName = r.GetString(10);
                legalName = r.IsDBNull(11) ? null : r.GetString(11);
            }

            if (status != "paid")
                throw ProblemException.Conflict("invoice_not_paid", $"A fatura {invNumber} não está paga.");
            if (paid <= 0m)
                throw new ProblemException(422, "fiscal_no_services", "Fatura sem valor", "A fatura foi paga com os créditos: não há valor para a NFS-e.");

            var settings = await LockSettingsAsync(conn, tx, tok);
            if (!settings.NfseEnabled)
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta", "A emissão da NFS-e da plataforma não está ligada em Admin › Fiscal.");

            var missing = ComputeMissing(settings, now);
            if (missing.Count > 0)
            {
                var labels = missing.Select(m => MissingLabels.GetValueOrDefault(m, m));
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta",
                    $"Para emitir a NFS-e da plataforma, falta {string.Join(", ", labels)}. Complete em Admin › Fiscal.");
            }

            {
                var existsCmd = conn.Sql("""
                    select exists (
                        select 1 from platform_fiscal_document
                        where invoice_id = $1 and status in ('pending', 'authorized', 'cancelling')
                    )
                    """, tx);
                if ((bool)(await existsCmd.ExecuteScalarAsync([invoiceId], tok) ?? false))
                    throw ProblemException.Conflict("fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento.");
            }

            var customerName = string.IsNullOrEmpty(legalName) ? companyName : legalName;
            if (customerName.Length > 300) customerName = customerName[..300];
            var descBase = string.IsNullOrEmpty(settings.NfseDescription) ? DefaultDescription : settings.NfseDescription;
            var dayStart = PlatformShared.SaoPauloLocal(periodStart).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var dayEnd = PlatformShared.SaoPauloLocal(periodEnd.AddSeconds(-1)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var serviceDescription = $"{descBase}\nAssinatura decisao.net, plano {planName}, período de {dayStart} a {dayEnd}\nFatura {invNumber}";

            var dpsRequest = new JsonObject
            {
                ["referencia"] = docId.ToString(),
                ["ambiente"] = settings.NfseEnvironment,
                ["prestador"] = new JsonObject
                {
                    ["cnpj"] = settings.Cnpj,
                    ["inscricaoMunicipal"] = settings.MunicipalRegistration,
                    ["codigoMunicipio"] = settings.CityIbgeCode
                },
                ["tomador"] = new JsonObject
                {
                    ["cnpj"] = companyId,
                    ["razaoSocial"] = customerName
                },
                ["servico"] = new JsonObject
                {
                    ["codigoNacional"] = settings.NfseNationalCode,
                    ["descricao"] = serviceDescription,
                    ["valor"] = PlatformShared.FormatMoney(paid),
                    ["aliquotaIss"] = PlatformShared.FormatMoney(settings.NfseIssRate ?? 0m)
                }
            };

            {
                var ins = conn.Sql("""
                    insert into platform_fiscal_document (
                        id, company_id, invoice_id, invoice_number, kind, environment, status,
                        customer_name, amount, request, messages, next_check_at,
                        created_at, created_by, updated_at, updated_by)
                    values ($1, $2, $3, $4, 'nfse', $5, 'pending', $6, $7, $8, '[]'::jsonb, $9, $9, $10, $9, $10)
                    """, tx);
                await ins.ExecuteAsync([
                    docId,
                    companyId,
                    invoiceId,
                    invNumber,
                    settings.NfseEnvironment,
                    customerName,
                    paid,
                    PgSql.Typed(NpgsqlDbType.Jsonb, dpsRequest.ToJsonString()),
                    now,
                    caller.AccountId
                ], tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.invoice_nfse_issued", "invoice", invoiceId.ToString(),
                new JsonObject { ["document"] = docId.ToString(), ["number"] = invNumber }, now, tok);

            return (
                Settings: settings,
                InvoiceNumber: invNumber,
                CompanyId: companyId,
                CustomerName: customerName,
                ServiceDescription: serviceDescription,
                Paid: paid);
        }, ct);

        await ProcessMunicipalNfseAsync(
            db, sealer, storage, nfse, docId, caller.AccountId,
            emissionData.Settings, emissionData.InvoiceNumber, emissionData.CompanyId,
            emissionData.CustomerName, emissionData.ServiceDescription, emissionData.Paid, ct);

        return await db.ReadGlobalAsync((conn, tok) => LoadDocumentViewAsync(conn, docId, tok), ct);
    }
}
