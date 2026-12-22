using System.Text.RegularExpressions;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record RoleInput(string? Code, string? Name, string? Description, string[]? PermissionCodes);
internal sealed record RoleView(Guid Id, string Code, string Name, string? Description, bool IsSystem, string[] PermissionCodes);

internal sealed partial class AuthFlow
{
    // Each built-in profile has a stable reference. Its effective key includes tenant and company.
    private static readonly Dictionary<string, Guid> BuiltInIds = new()
    {
        ["owner"] = new("019b76da-a800-7000-8000-000000000001"),
        ["admin"] = new("019b76da-a800-7000-8000-000000000002"),
        ["manager"] = new("019b76da-a800-7000-8000-000000000003"),
        ["seller"] = new("019b76da-a800-7000-8000-000000000004"),
        ["technician"] = new("019b76da-a800-7000-8000-000000000005"),
        ["stock_keeper"] = new("019b76da-a800-7000-8000-000000000006"),
        ["finance"] = new("019b76da-a800-7000-8000-000000000007")
    };
    private RoleView[] roles = [];
    private Profile[] overrides = [];
    private bool Owner => membership.Roles.Contains("owner");
    /// <summary>Checks the effective permission set for the selected membership.</summary>
    private bool Can(string permission) => Owner || Permissions.Contains(permission);
    /// <summary>Returns a lookup failure without revealing records outside this scope.</summary>
    private static IResult Missing() => Error(404, "not_found");
    /// <summary>Rejects directory operations beyond the caller's grants.</summary>
    private static IResult Refused() => Error(403, "forbidden");

    /// <summary>Limits the directory operation to the selected company.</summary>
    private IQueryable<T> Scoped<T>() where T : class, ICompanyRow => db.Set<T>()
        .Where(x => x.TenantId == db.Scope.TenantId && x.CompanyId == db.Scope.CompanyId);

    /// <summary>Projects a role and its grants for directory clients.</summary>
    private static RoleView View(Profile p) => new(p.Id, p.Code, p.Name, p.Description,
        BuiltInIds.ContainsKey(p.Code), p.PermissionCodes);

    /// <summary>Loads the roles used to resolve effective permissions.</summary>
    private async Task LoadRoles()
    {
        overrides = await Scoped<Profile>().ToArrayAsync(ct);
        roles = Catalog.Roles.Where(r => overrides.All(p => p.Code != r.Code))
            .Select(r => new RoleView(BuiltInIds[r.Code], r.Code, r.Name, r.Description, true, r.Permissions))
            .Concat(overrides.Where(p => !p.Archived).Select(View)).OrderBy(r => r.Name).ToArray();
    }

    /// <summary>Serializes directory changes that depend on the same ownership state.</summary>
    private Task LockDirectory(Guid companyId) => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({companyId.ToString()}, 0))", ct);

    /// <summary>Enables directory visibility in PostgreSQL for this transaction after the caller checks access.</summary>
    private async Task DirectoryAccess()
    {
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.directory', 'on', true)", ct);
    }

    /// <summary>Applies directory paging to a bounded result set.</summary>
    private IResult Page<T>(IEnumerable<T> source)
    {
        var rows = source.ToArray();
        var (skip, size) = DirectoryPage(rows.Length);
        return Results.Ok(rows.Skip(skip).Take(size));
    }

    private async Task<T[]> DirectoryRows<T>(IOrderedQueryable<T> rows)
    {
        var (skip, size) = DirectoryPage(await rows.CountAsync(ct));
        return await rows.Skip(skip).Take(size).ToArrayAsync(ct);
    }

    private (int Skip, int Size) DirectoryPage(int total)
    {
        var query = requestContext.Request.Query;
        var page = int.TryParse(query["page"], out var p) ? Math.Clamp(p, 0, 1000000) : 0;
        var size = int.TryParse(query["size"], out var s) ? Math.Clamp(s, 1, 200) : 50;
        requestContext.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (page * size, size);
    }

    /// <summary>Lists permission definitions available to role editors.</summary>
    internal IResult ListPermissions() => Can("roles.read") ? Results.Ok(Catalog.Permissions
        .GroupBy(p => p.Module).Select(g => new { module = g.Key,
            permissions = g.Select(x => new { x.Code, x.Description }) })) : Refused();

    /// <summary>Lists roles in the selected company.</summary>
    internal IResult ListRoles() => Can("roles.read") || Can("users.invite") || Can("users.update")
        ? Page(roles) : Refused();

    /// <summary>Resolves one role without crossing the company boundary.</summary>
    internal IResult GetRole(Guid id) => !Can("roles.read") ? Refused()
        : roles.FirstOrDefault(x => x.Id == id) is { } role ? Results.Ok(role) : Missing();

    /// <summary>Prevents granting authority the caller cannot delegate.</summary>
    private bool CanDelegate(RoleView role) => Owner ||
        (membership.AllStores && role.Code != "owner" && role.PermissionCodes.All(Can));

    /// <summary>Validates delegated permissions before creating or updating a role.</summary>
    internal IResult SaveRole(Guid? id, RoleInput input)
    {
        if (!Can(id == null ? "roles.create" : "roles.update")) return Refused();
        var old = roles.SingleOrDefault(x => x.Id == id);
        if (id != null && old == null) return Missing();
        if (old?.Code == "owner") return Error(409, "conflict");
        if (old != null && !CanDelegate(old)) return Refused();
        var code = input.Code?.Trim() ?? "";
        if (!Regex.IsMatch(code, "^[a-z][a-z0-9_]{1,49}$") || old != null && old.Code != code)
            return Invalid("code");
        if (id == null && (roles.Any(r => r.Code == code) || overrides.Any(r => r.Code == code)))
            return Error(409, "duplicate");
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 150) return Invalid("name");
        if (input.PermissionCodes == null || input.PermissionCodes.Any(x => !Catalog.IsKnown(x)))
            return Invalid("permissionCodes");
        if (!input.PermissionCodes.All(Can)) return Refused();
        var profile = overrides.SingleOrDefault(p => p.Id == id);
        if (profile == null)
        {
            profile = new Profile { TenantId = company.TenantId, CompanyId = company.Id,
                Id = id ?? Ids.New(), Code = code, Name = input.Name };
            db.Add(profile);
        }
        profile.Name = input.Name.Trim();
        profile.Description = input.Description;
        profile.PermissionCodes = input.PermissionCodes.Distinct().Order().ToArray();
        return Results.Json(View(profile), statusCode: id == null ? 201 : 200);
    }

    /// <summary>Removes a role only when directory constraints allow it.</summary>
    internal async Task<IResult> DeleteRole(Guid id)
    {
        if (!Can("roles.delete")) return Refused();
        var role = roles.SingleOrDefault(x => x.Id == id);
        if (role == null) return Missing();
        if (role.IsSystem) return Error(409, "cannot_delete");
        if (!CanDelegate(role)) return Refused();
        await DirectoryAccess();
        if (await Scoped<CompanyUser>().AnyAsync(x => x.Roles.Contains(role.Code), ct) ||
            await Scoped<Invitation>().AnyAsync(x => x.AcceptedAt == null && x.RevokedAt == null && x.ExpiresAt > DateTime.UtcNow && x.RoleIds.Contains(id), ct))
            return Error(409, "cannot_delete");
        overrides.Single(x => x.Id == id).Archived = true;
        return Results.NoContent();
    }
}
