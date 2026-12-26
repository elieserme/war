using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> CancelDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        var body = await ReadJsonObjectAsync(ctx, required: true, ct);
        var errors = new ValidationErrors();
        var reason = (GetString(body, "reason") ?? string.Empty).Trim();
        if (RuneLength(reason) is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");

        var code = (GetString(body, "code") ?? string.Empty).Trim();
        if (RuneLength(code) > 10)
            errors.Add("code", "Até 10 caracteres.");
        errors.ThrowIfAny();

        if (doc.Status != "authorized")
            throw InvalidStatus(doc.Status, "cancelar");

        var now = DateTimeOffset.UtcNow;
        if (doc.Kind == "nfe" && doc.AuthorizedAt is { } nfeAt && now - nfeAt > TimeSpan.FromHours(24))
        {
            throw new ProblemException(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NF-e só pode ser cancelada até 24 horas depois da autorização. Depois disso, emita uma NF-e de devolução ou procure a SEFAZ do estado.");
        }
        if (doc.Kind == "nfce" && doc.AuthorizedAt is { } nfceAt && now - nfceAt > TimeSpan.FromHours(24))
        {
            throw new ProblemException(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NFC-e só pode ser cancelada até 24 horas depois da autorização (em muitos estados, só nos primeiros 30 minutos). Depois disso, procure a SEFAZ do estado.");
        }

        var (state, cityIbge) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("select state, city_ibge_code from company where id = $1");
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Empresa");
            return (r.IsDBNull(0) ? "SP" : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1));
        }, ct);

        bool approved;
        JsonArray messages;
        string? rejectedDetail = null;

        if (doc.Kind is "nfe" or "nfce")
        {
            if (string.IsNullOrWhiteSpace(doc.AccessKey) || string.IsNullOrWhiteSpace(doc.VerificationCode))
                throw ProblemException.Conflict("fiscal_missing_protocol", "Documento sem chave de acesso ou protocolo de autorização.");

            var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
            var resp = await worker.CancelNfeAsync(new WorkerCancelNfeRequest(
                UfCode: LocalNfseService.UfToIbgeCode(state),
                Model: doc.Kind == "nfce" ? ModelNfce : ModelNfe,
                Production: doc.Environment == "producao",
                PfxBase64: cert.PfxBase64,
                Password: cert.Password,
                EmitterCnpj: caller.CompanyId,
                AccessKey: doc.AccessKey,
                Protocol: doc.VerificationCode,
                Justification: reason), ct);

            approved = resp.Approved;
            var codeStr = resp.StatusCode.ToString(CultureInfo.InvariantCulture);
            messages = MakeMessagesArray((codeStr, resp.Reason, null));
            if (!approved)
                rejectedDetail = $"A SEFAZ recusou o cancelamento. {codeStr} {resp.Reason}".Trim();
        }
        else
        {
            var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
            if (cert is null || string.IsNullOrWhiteSpace(doc.Number) || !int.TryParse(cityIbge, out var ibge))
                throw ProblemException.Conflict("fiscal_not_configured", "Confira o certificado, o número da nota e o município.");
            var result = await nfse.ExecuteAsync(new("cancel", ibge, doc.Environment == "producao",
                Convert.FromBase64String(cert.PfxBase64), cert.Password, Number: doc.Number,
                Code: string.IsNullOrEmpty(code) ? "1" : code, Reason: reason), ct);
            approved = result.Authorized;
            messages = MakeMessagesArray(result.Messages.Select(m => (m.Code, m.Message, (string?)null)).ToArray());
            if (!approved)
                rejectedDetail = "A prefeitura não confirmou o cancelamento.";
        }

        if (!approved)
            throw new ProblemException(422, "fiscal_rejected", "Cancelamento recusado", rejectedDetail ?? "O cancelamento foi recusado.");

        var msgsJson = messages.ToJsonString();
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await tx.Sql("""
            update fiscal_document
            set status = 'cancelled',
                cancel_reason = $1,
                cancel_requested_at = $2,
                cancelled_at = $2,
                messages = $3::jsonb,
                next_check_at = null,
                updated_at = $2,
                updated_by = $4
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $5 and deleted_at is null)
              and id = $6
            """).ExecuteAsync([
            reason,
            tx.Now,
            PgSql.Typed(NpgsqlDbType.Jsonb, msgsJson),
            caller.UserId,
            caller.CompanyId,
            id
        ], ct);
        await tx.CommitAsync(ct);

        var updated = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildDocumentView(updated), AppJsonContext.Default.JsonObject);
    }
}
