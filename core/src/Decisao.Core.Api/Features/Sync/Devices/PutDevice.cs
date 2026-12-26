using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Sync;

public static partial class SyncEndpoints
{
    private static readonly HashSet<string> ValidPlatforms = new(StringComparer.Ordinal) { "ios", "android", "windows" };

    private static async Task<IResult> PutDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        var errors = new ValidationErrors();
        void MaxLen(string field, string? value, int max)
        {
            if (value is not null && value.EnumerateRunes().Count() > max)
                errors.Add(field, $"tamanho deve ser entre 0 e {max}");
        }

        var platform = AuthParitySupport.OptionalString(body, "platform");
        if (platform is null)
            errors.Add("platform", "não deve ser nulo");
        else if (!ValidPlatforms.Contains(platform))
            errors.Add("platform", "deve corresponder a \"ios|android|windows\"");

        var name = AuthParitySupport.OptionalString(body, "name");
        var appVersion = AuthParitySupport.OptionalString(body, "appVersion");
        var pushTokenSent = body.TryGetPropertyValue("pushToken", out var ptNode) && ptNode is not null;
        var pushToken = pushTokenSent ? ptNode!.GetValue<string>() : null;

        MaxLen("name", name, 100);
        MaxLen("appVersion", appVersion, 30);
        MaxLen("pushToken", pushToken, 255);

        long pendingLong = 0;
        if (body.TryGetPropertyValue("pending", out var pendNode) && pendNode is not null)
        {
            if (pendNode is JsonValue jv && jv.TryGetValue<long>(out var p))
                pendingLong = p;
            else
                errors.Add("pending", "Informe de 0 a 1000000.");
        }
        if (pendingLong is < 0 or > 1_000_000)
            errors.Add("pending", "Informe de 0 a 1000000.");

        errors.ThrowIfAny();
        caller.Require("products.read");

        var pending = (int)pendingLong;
        SyncDeviceResponse result;
        bool created;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            {
                var lockCmd = tx.Sql(
                "select user_id, number, push_token, revoked_at, created_at from sync_device where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 for update");
                await using var r = await lockCmd.ExecuteReaderAsync([caller.CompanyId, deviceId], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                {
                    created = true;
                    await r.CloseAsync();

                    // New devices have no row to lock. Serialize number allocation within this company.
                    await tx.Sql("select pg_advisory_xact_lock(hashtext($1))").ExecuteAsync(["sync_device:" + caller.CompanyId], ct);

                    int nextNum;
                    {
                        var numCmd = tx.Sql("select coalesce(max(number), 0) + 1 from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)");
                        nextNum = Convert.ToInt32(await numCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid], ct), CultureInfo.InvariantCulture);
                    }

                    var initialPush = string.IsNullOrEmpty(pushToken) ? null : pushToken;
                    await tx.Sql("""
                        insert into sync_device (
                            company_uuid, id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, created_at)
                        values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $10)
                        """).ExecuteAsync([
                        caller.CompanyId,
                        deviceId,
                        caller.UserId,
                        nextNum,
                        platform!,
                        name,
                        appVersion,
                        initialPush,
                        pending,
                        tx.Now
                    ], ct);

                    result = new SyncDeviceResponse(
                        deviceId, caller.UserId, nextNum, platform!, name, appVersion,
                        !string.IsNullOrEmpty(initialPush), pending,
                        FormatInstant(tx.Now), null, FormatInstant(tx.Now));
                }
                else
                {
                    created = false;
                    var existingUserId = r.GetGuid(0);
                    var existingNumber = r.GetInt32(1);
                    var existingPush = r.IsDBNull(2) ? null : r.GetString(2);
                    var revokedAt = r.IsDBNull(3) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(3);
                    var createdAt = r.GetFieldValue<DateTimeOffset>(4);
                    await r.CloseAsync();

                    if (revokedAt.HasValue) throw DeviceRevoked();
                    if (existingUserId != caller.UserId) throw DeviceConflict();

                    var newPush = pushTokenSent
                        ? (string.IsNullOrEmpty(pushToken) ? null : pushToken)
                        : existingPush;

                    await tx.Sql("""
                        update sync_device
                        set platform = $1, name = $2, app_version = $3, push_token = $4, pending = $5, last_seen_at = $6
                        where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $7 and deleted_at is null)
                          and id = $8
                        """).ExecuteAsync([
                        platform!,
                        name,
                        appVersion,
                        newPush,
                        pending,
                        tx.Now,
                        caller.CompanyId,
                        deviceId
                    ], ct);

                    result = new SyncDeviceResponse(
                        deviceId, existingUserId, existingNumber, platform!, name, appVersion,
                        !string.IsNullOrEmpty(newPush), pending,
                        FormatInstant(tx.Now), null, FormatInstant(createdAt));
                }
            }
            await tx.CommitAsync(ct);
        }

        if (created)
        {
            ctx.Response.Headers.Location = "/v1/sync/devices/" + deviceId;
            return Results.Json(result, AppJsonContext.Default.SyncDeviceResponse, statusCode: StatusCodes.Status201Created);
        }
        return Results.Json(result, AppJsonContext.Default.SyncDeviceResponse);
    }
}
