using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Sync;

// The devices that sync (docs/13 §3.1): a phone or a desktop registers itself with an id it
// makes (PUT, an upsert), gets a short number in the company for its provisional codes, and
// tells how much it still has to send (pending) each time it syncs. Who edits the users revokes
// a device (a phone lost): from then on its sync answers 401 device_revoked.

[BodyName("device")]
public sealed class DeviceRequest
{
    private readonly string? pushToken;

    public string? Platform { get; init; }
    public string? Name { get; init; }
    public string? AppVersion { get; init; }

    /// <summary>The push token of Expo; kept when not sent, "" clears it</summary>
    public string? PushToken
    {
        get => pushToken;
        init
        {
            pushToken = value;
            PushTokenSent = value is not null;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PushTokenSent { get; private init; }

    /// <summary>The items in the queue of the device</summary>
    public long? Pending { get; init; }
}

/// <summary>A device that syncs</summary>
public sealed record DeviceView(Guid Id, Guid UserId, int Number, string Platform, string? Name, string? AppVersion, bool HasPushToken,
    int Pending, DateTime LastSeenAt, DateTime? RevokedAt, DateTime CreatedAt)
{
    public static DeviceView Of(SyncDevice d) => new(d.Id, d.UserId, d.Number, d.Platform, d.Name, d.AppVersion,
        !string.IsNullOrEmpty(d.PushToken), d.Pending, d.LastSeenAt, d.RevokedAt, d.CreatedAt);
}

public static class Devices
{
    public const string UsersRead = "users.read";
    public const string UsersUpdate = "users.update";

    public static Exception Revoked() =>
        Problem.Unauthorized("device_revoked", "Este aparelho foi desconectado: entre de novo.").ToException();

    public static Exception OtherUsers() =>
        Problem.Conflict("device_conflict", "Este aparelho está registrado para outro usuário.").ToException();

    /// <summary>
    /// The device a sync names (?deviceId=): 401 device_revoked for a revoked one, 409 for another
    /// user's; one not registered yet passes (the desktop syncs without a device)
    /// </summary>
    public static async Task Check(AppDbContext db, Caller caller, QueryParams query, CancellationToken ct)
    {
        if (query.Get("deviceId") is not { } text)
        {
            return;
        }
        if (!Guid.TryParse(text, out var id))
        {
            throw Problem.Invalid("deviceId", "Informe um id válido.").ToException();
        }
        var device = await db.SyncDevices.AsNoTracking().Where(d => d.Id == id).Select(d => new { d.UserId, d.RevokedAt })
            .FirstOrDefaultAsync(ct);
        if (device is null)
        {
            return;
        }
        if (device.RevokedAt is not null)
        {
            throw Revoked();
        }
        if (device.UserId != caller.UserId)
        {
            throw OtherUsers();
        }
    }

    /// <summary>The caller with an active membership</summary>
    public static async Task<Caller> Member(Authenticator authenticator)
    {
        var caller = await authenticator.Caller();
        caller.Company();
        return caller.Access.Active ? caller : throw AuthProblems.Inactive();
    }
}

/// <summary>PUT /v1/sync/devices/{id}: registers the device (201) or tells it was seen (200)</summary>
public sealed class PutDevice(AppDbContext db, Writes writes, Authenticator authenticator) : Endpoint<DeviceRequest, DeviceView>
{
    private static readonly HashSet<string> Platforms = ["ios", "android", "windows"];

    public override void Configure()
    {
        Put("/v1/sync/devices/{id}");
    }

    public override async Task HandleAsync(DeviceRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var errors = new Dictionary<string, List<string>>();
        void Max(string field, string? value, int max)
        {
            if (value is not null && value.EnumerateRunes().Count() > max)
            {
                errors[field] = [$"tamanho deve ser entre 0 e {max}"];
            }
        }
        if (r.Platform is null)
        {
            errors["platform"] = ["não deve ser nulo"];
        }
        else if (!Platforms.Contains(r.Platform))
        {
            errors["platform"] = ["deve corresponder a \"ios|android|windows\""];
        }
        Max("name", r.Name, 100);
        Max("appVersion", r.AppVersion, 30);
        Max("pushToken", r.PushToken, 255);
        if (r.Pending is < 0 or > 1_000_000)
        {
            errors["pending"] = ["Informe de 0 a 1000000."];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
        caller.Company();
        caller.Require("products.read");
        var pending = (int)(r.Pending ?? 0);
        SyncDevice? device;
        bool created;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var now = Clock.Now();
            device = await db.SyncDevices
                .FromSql($"select * from sync_device where tenant_id = {caller.CompanyId} and id = {id} for update").FirstOrDefaultAsync(ct);
            created = device is null;
            if (device is null)
            {
                // The numbers of the company, one at a time
                await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({"sync_device:" + caller.CompanyId}))", ct);
                device = new SyncDevice
                {
                    Id = id, UserId = caller.UserId, Number = (await db.SyncDevices.MaxAsync(d => (int?)d.Number, ct) ?? 0) + 1,
                    Platform = r.Platform!, Name = r.Name, AppVersion = r.AppVersion, PushToken = r.PushToken, Pending = pending,
                    LastSeenAt = now, CreatedAt = now,
                };
                db.SyncDevices.Add(device);
            }
            else if (device.RevokedAt is not null)
            {
                throw Devices.Revoked();
            }
            else if (device.UserId != caller.UserId)
            {
                throw Devices.OtherUsers();
            }
            else
            {
                (device.Platform, device.Name, device.AppVersion, device.Pending, device.LastSeenAt) =
                    (r.Platform!, r.Name, r.AppVersion, pending, now);
                if (r.PushTokenSent)
                {
                    device.PushToken = string.IsNullOrEmpty(r.PushToken) ? null : r.PushToken;
                }
            }
            await write.Commit(ct);
        }
        if (created)
        {
            HttpContext.Response.Headers.Location = "/v1/sync/devices/" + id;
            await Send.ResponseAsync(DeviceView.Of(device), 201, ct);
            return;
        }
        await Send.OkAsync(DeviceView.Of(device), ct);
    }
}

/// <summary>GET /v1/sync/devices?userId=: the caller's devices; another user's with users.read</summary>
public sealed class ListDevices(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<DeviceView>>
{
    public override void Configure()
    {
        Get("/v1/sync/devices");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Devices.Member(authenticator);
        var user = caller.UserId;
        if (QueryParams.Of(HttpContext.Request).Get("userId") is { } text)
        {
            user = Guid.TryParse(text, out var parsed) ? parsed : throw Problem.Invalid("userId", "Informe um id válido.").ToException();
        }
        if (user != caller.UserId)
        {
            caller.Require(Devices.UsersRead);
        }
        var list = await db.SyncDevices.AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.Number).ToListAsync(ct);
        await Send.OkAsync(list.Select(DeviceView.Of).ToList(), ct);
    }
}

/// <summary>GET /v1/sync/devices/{id}: 404 for another user's without users.read</summary>
public sealed class GetDevice(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<DeviceView>
{
    public override void Configure()
    {
        Get("/v1/sync/devices/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await Devices.Member(authenticator);
        var device = await db.SyncDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null || (device.UserId != caller.UserId && !caller.Can(Devices.UsersRead)))
        {
            throw Problem.NotFound().ToException();
        }
        await Send.OkAsync(DeviceView.Of(device), ct);
    }
}

/// <summary>
/// DELETE /v1/sync/devices/{id}: revokes the device (its own, or another user's with
/// users.update); it stays listed, and its sync answers 401 device_revoked from then on
/// </summary>
public sealed class RevokeDevice(AppDbContext db, Writes writes, Authenticator authenticator) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/sync/devices/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await Devices.Member(authenticator);
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var device = await db.SyncDevices
                .FromSql($"select * from sync_device where tenant_id = {caller.CompanyId} and id = {id} for update").FirstOrDefaultAsync(ct)
                ?? throw Problem.NotFound().ToException();
            if (device.UserId != caller.UserId)
            {
                if (!caller.Can(Devices.UsersRead))
                {
                    throw Problem.NotFound().ToException();
                }
                caller.Require(Devices.UsersUpdate);
            }
            if (device.RevokedAt is null)
            {
                (device.RevokedAt, device.PushToken) = (Clock.Now(), null);
            }
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
