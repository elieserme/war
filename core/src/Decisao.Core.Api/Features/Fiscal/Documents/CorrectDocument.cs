using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> CorrectDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        var body = await ReadJsonObjectAsync(ctx, required: false, ct);
        var rawText = body is not null && body.ContainsKey("text")
            ? GetString(body, "text")
            : GetString(body, "correction");
        var text = (rawText ?? string.Empty).Trim();

        if (RuneLength(text) is < 15 or > 1000)
            throw ProblemException.Invalid("text", "A correção tem de 15 a 1000 caracteres.");
        if (text.IndexOfAny(['\r', '\n', '\t']) >= 0)
            throw ProblemException.Invalid("text", "A correção é uma linha só, sem quebras.");

        if (doc.Kind == "nfce")
        {
            throw new ProblemException(422, "fiscal_correction_nfce", "NFC-e sem carta de correção",
                "A NFC-e não tem carta de correção: cancele e emita outra.");
        }
        if (doc.Kind != "nfe")
        {
            throw new ProblemException(422, "fiscal_correction_nfse", "NFS-e sem carta de correção",
                "A NFS-e não tem carta de correção: cancele e emita outra, se a prefeitura permitir.");
        }
        if (doc.Status != "authorized" || string.IsNullOrWhiteSpace(doc.AccessKey))
            throw InvalidStatus(doc.Status, "corrigir");

        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        short sequence;
        string state;
        var eventId = Guid.CreateVersion7();

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            {
                var lockCmd = tx.Sql("select c.state from fiscal_document fd join company c on c.company_uuid = fd.company_uuid where fd.tenant_id = $1 and fd.company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and fd.id = $3 for update of fd");
                var obj = await lockCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct);
                state = obj is string s && !string.IsNullOrWhiteSpace(s) ? s : "SP";
            }

            var cntCmd = tx.Sql("""
                select count(*)
                from fiscal_event
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and document_id = $3 and status in ('pending', 'registered')
                """);
            var sent = (long)(await cntCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct) ?? 0L);
            if (sent >= 20)
            {
                throw new ProblemException(422, "fiscal_correction_limit", "Limite de cartas de correção",
                    "A NF-e já tem 20 cartas de correção, o máximo da SEFAZ.");
            }

            await CheckPlanFiscalLimitAsync(tx.Connection, tx.Transaction, caller.CompanyId, tx.Now, ct);
            sequence = (short)(sent + 1);

            await tx.Sql("""
                insert into fiscal_event (
                    company_uuid, id, kind, environment, document_id, sequence, model, text, status,
                    messages, next_check_at, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, 'correction', $3, $4, $5, 55, $6, 'pending', '[]'::jsonb, $7, $7, $8, $7, $8)
                """).ExecuteAsync([caller.CompanyId, eventId, doc.Environment, id, sequence, text, tx.Now, caller.UserId], ct);
            await tx.CommitAsync(ct);
        }

        var workerResp = await worker.SendCartaCorrecaoAsync(new WorkerCceNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(state),
            Production: doc.Environment == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            AccessKey: doc.AccessKey,
            SequenceNumber: sequence,
            CorrectionText: text), ct);

        var (finalStatus, messages) = EventOutcome(workerResp);
        var xmlPath = await StoreEventXmlAsync(storage, caller.CompanyId, eventId, workerResp.RawReturnXml, ct);
        await SaveEventStateAsync(db, caller, eventId, finalStatus, workerResp.Protocol, messages, xmlPath, null, ct);

        if (!workerResp.Approved)
        {
            var codeStr = workerResp.StatusCode.ToString(CultureInfo.InvariantCulture);
            throw new ProblemException(422, "fiscal_rejected", "Carta de correção recusada",
                $"A SEFAZ recusou a carta de correção. {codeStr} {workerResp.Reason}".Trim());
        }

        var fullView = await BuildFullDocumentViewAsync(db, caller.CompanyId, doc, ct);
        return Results.Json(fullView, AppJsonContext.Default.JsonObject);
    }
}
