using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>The sessions of the users: a family of refresh tokens, each one replacing the last</summary>
public static class RefreshTokens
{
    /// <summary>Ends a session</summary>
    public static Task RevokeFamily(AppDbContext db, Guid family, CancellationToken ct = default)
    {
        var now = Clock.Now();
        return db.RefreshTokens.Where(t => t.FamilyId == family && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>Ends every session of the user, but the one kept</summary>
    public static Task RevokeUser(AppDbContext db, Guid user, Guid? kept, CancellationToken ct = default)
    {
        var now = Clock.Now();
        return db.RefreshTokens.Where(t => t.UserId == user && t.RevokedAt == null && (kept == null || t.FamilyId != kept))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>The user, locked for the rest of the write</summary>
    public static Task<CustomUser> LockUser(AppDbContext db, Guid id, CancellationToken ct = default) =>
        db.CustomUsers.FromSql($"select * from custom_user where id = {id} for update").FirstAsync(ct);

    /// <summary>The rules of a new password, as a 422 of the field</summary>
    public static void CheckPolicy(string field, string password, string email)
    {
        var errors = Passwords.PolicyErrors(password, email);
        if (errors.Count > 0)
        {
            throw Problem.Validation(new Dictionary<string, List<string>> { [field] = errors }).ToException();
        }
    }
}
