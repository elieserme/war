using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record DeviceInput(string Platform, string? Name = null, string? AppVersion = null,
    int Pending = 0, string? PushToken = null);

internal sealed partial class CatalogService
{
    /// <summary>Scopes device records to the current synchronization context.</summary>
    private IQueryable<SyncDevice> Devices() => db.Set<SyncDevice>()
        .Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Projects a device registration and its synchronization state.</summary>
    private static object DeviceView(SyncDevice d) => new
    {
        d.Id, d.UserId, d.Number, d.Platform, d.Name, d.AppVersion, d.Pending, d.CreatedAt, d.LastSeenAt,
        d.RevokedAt, hasPushToken = d.ProtectedPushToken != null
    };

    /// <summary>Lists devices available for synchronization administration.</summary>
    internal async Task<IResult> ListDevices()
    {
        var user = Filter("userId") ?? db.Scope.ActorId;
        if (user != db.Scope.ActorId) Require("users.read");
        var rows = await Devices().Where(x => x.UserId == user).OrderBy(x => x.Number).ToListAsync(Ct);
        return Results.Ok(rows.Select(DeviceView));
    }

    /// <summary>Loads or revokes a device registration within the current scope.</summary>
    internal async Task<IResult> Device(Guid id, bool revoke)
    {
        if (revoke) await DeviceLock();
        var row = await Devices().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (row.UserId != db.Scope.ActorId) Require(revoke ? "users.update" : "users.read");
        if (!revoke) return Results.Ok(DeviceView(row));
        row.RevokedAt ??= DateTime.UtcNow;
        row.ProtectedPushToken = null;
        return Results.NoContent();
    }

    // A separate company lock keeps concurrent first registrations from sharing a short number.
    /// <summary>Serializes competing operations on the same device registration.</summary>
    private Task DeviceLock() => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({Company.ToString()}, 74))", Ct);

    /// <summary>Registers a terminal or recovers its existing device number.</summary>
    internal async Task<IResult> RegisterDevice(Guid id, DeviceInput input)
    {
        if (!Ids.IsV7(id)) throw Invalid("id");
        if (input.Platform is not ("android" or "ios" or "windows")) throw Invalid("platform");
        if (input.Name?.Length > 100) throw Invalid("name");
        if (input.AppVersion?.Length > 50) throw Invalid("appVersion");
        if (input.Pending < 0) throw Invalid("pending");
        if (input.PushToken?.Length > 4096) throw Invalid("pushToken");
        await DeviceLock();
        var row = await Devices().SingleOrDefaultAsync(x => x.Id == id, Ct);
        var created = row == null;
        var now = DateTime.UtcNow;
        if (row == null)
        {
            row = new SyncDevice { TenantId = Tenant, CompanyId = Company, Id = id, UserId = db.Scope.ActorId,
                Number = (await Devices().MaxAsync(x => (int?)x.Number, Ct) ?? 0) + 1,
                Platform = input.Platform, CreatedAt = now };
            db.Add(row);
        }
        if (row.UserId != db.Scope.ActorId || row.Platform != input.Platform) throw Problem(409, "device_conflict");
        if (row.RevokedAt != null) throw Problem(401, "device_revoked");
        row.Name = input.Name;
        row.AppVersion = input.AppVersion;
        row.Pending = input.Pending;
        row.LastSeenAt = now;
        if (input.PushToken != null)
            row.ProtectedPushToken = input.PushToken.Length == 0 ? null :
                protection.CreateProtector("sync.push.v1", Tenant.ToString(), Company.ToString(), id.ToString()).Protect(input.PushToken);
        return Results.Json(DeviceView(row), statusCode: created ? 201 : 200);
    }
}
