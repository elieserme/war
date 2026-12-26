using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

public static partial class SyncEndpoints
{
    private static ProblemException DeviceRevoked() =>
        ProblemException.Unauthorized("device_revoked", "Este aparelho foi desconectado: entre de novo.");

    private static ProblemException DeviceConflict() =>
        ProblemException.Conflict("device_conflict", "Este aparelho está registrado para outro usuário.");

    private static async Task CheckDeviceQueryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var text = query["deviceId"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!Guid.TryParse(text.Trim(), out var deviceId))
            throw ProblemException.Invalid("deviceId", "Informe um id válido.");

        var cmd = conn.Sql("select user_id, revoked_at from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3", tx);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: ct);
        if (!await r.ReadAsync(ct)) return;
        var ownerId = r.GetGuid(0);
        var revoked = !r.IsDBNull(1);
        if (revoked) throw DeviceRevoked();
        if (ownerId != caller.UserId) throw DeviceConflict();
    }

    private static Guid ParseRouteId(string raw) =>
        Guid.TryParse(raw, out var id) ? id : throw ProblemException.Invalid("id", "Informe um id válido.");
}
