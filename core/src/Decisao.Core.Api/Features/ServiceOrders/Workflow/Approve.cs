using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> ApproveAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        bool? approved = null;
        if (body.TryGetPropertyValue("approved", out var appNode) && appNode is JsonValue appVal && appVal.TryGetValue<bool>(out var appBool))
            approved = appBool;
        var approvedByName = AuthParitySupport.OptionalString(body, "approvedByName")?.Trim();
        var channel = (AuthParitySupport.OptionalString(body, "channel") ?? AuthParitySupport.OptionalString(body, "approvalChannel"))?.Trim();

        var errors = new ValidationErrors();
        if (approved is null)
            errors.Add("approved", "não deve ser nulo");
        if (approvedByName is not null && approvedByName.Length > 255)
            errors.Add("approvedByName", "deve ter no máximo 255 caracteres");
        if (!string.IsNullOrEmpty(channel) && channel is not ("presencial" or "whatsapp" or "telefone" or "email"))
            errors.Add("channel", "formato inválido");
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var current = existing.GetString("status") ?? string.Empty;
        if (current != "awaiting_approval")
            throw GenericCrudEngine.InvalidDocumentStatus(current, "aprovar");

        var updated = existing.Clone();
        updated.Set("approvalStatus", approved!.Value ? "approved" : "rejected");
        updated.Set("approvedAt", tx.Now);
        updated.Set("approvedByName", string.IsNullOrWhiteSpace(approvedByName) ? null : approvedByName);
        updated.Set("approvalChannel", string.IsNullOrWhiteSpace(channel) ? null : channel);

        if (approved.Value)
        {
            var by = string.IsNullOrWhiteSpace(approvedByName) ? "cliente" : approvedByName;
            updated.Set("status", "approved");
            await RecordStatusHistoryAsync(tx, id, current, "approved", $"Aprovada por {by}", ct);
        }
        else
        {
            await RecordStatusHistoryAsync(tx, id, current, current, "Orçamento recusado", ct);
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
