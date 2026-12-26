using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> RefreshEventAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var ev = await LoadEventRowAsync(db, caller.CompanyId, id, ct);

        if (ev.Status != "pending")
            return Results.Json(BuildEventView(ev), AppJsonContext.Default.JsonObject);

        var now = DateTimeOffset.UtcNow;
        var newStatus = ev.Status;
        var newProtocol = ev.Protocol;
        var newMessages = ev.MessagesJson;
        var newXmlPath = ev.XmlPath;

        var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        if (cert is not null)
        {
            var (state, docAccessKey) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var cCmd = conn.Sql("select state from company where id = $1");
                var st = (await cCmd.ExecuteScalarAsync([caller.CompanyId], token) as string) ?? "SP";

                string? accessKey = null;
                if (ev.DocumentId.HasValue)
                {
                    var dCmd = conn.Sql("select access_key from fiscal_document where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
                    accessKey = await dCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, ev.DocumentId.Value], token) as string;
                }
                return (st, accessKey);
            }, ct);

            try
            {
                var workerResp = await ResubmitEventAsync(worker, ev, cert, caller.CompanyId, state, docAccessKey, ct);
                if (workerResp is not null)
                {
                    (newStatus, newMessages) = EventOutcome(workerResp);
                    newProtocol = workerResp.Protocol ?? newProtocol;
                    newXmlPath = await StoreEventXmlAsync(storage, caller.CompanyId, id, workerResp.RawReturnXml, ct)
                        ?? newXmlPath;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A missing worker response leaves the event pending. A storage failure must not undo an approval.
                _ = ex;
            }
        }

        if (newStatus == "pending" && now - ev.CreatedAt > TimeSpan.FromHours(24))
        {
            newStatus = "error";
            newMessages = MakeMessagesArray(("timeout", "Sem resposta da SEFAZ em 24 horas.", null)).ToJsonString();
        }

        DateTimeOffset? nextCheckAt = newStatus != "pending"
            ? null
            : (now - ev.CreatedAt > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30));

        await SaveEventStateAsync(db, caller, id, newStatus, newProtocol, newMessages, newXmlPath, nextCheckAt, ct);

        var updated = await LoadEventRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildEventView(updated), AppJsonContext.Default.JsonObject);
    }
}
