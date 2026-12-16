using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>The sessions of the users: a family of refresh tokens, each one replacing the last</summary>
public static class RefreshTokens
{
    /// <summary>Ends a session</summary>
    public static Task RevokeFamily(AppDbContext db, Guid family, CancellationToken ct = default)
    {
        var now = Clock.Now();
        return db.Sql.Execute($"update refresh_token set revoked_at = {now} where family_id = {family} and revoked_at is null", ct);
    }

    /// <summary>Ends every session of the user, but the one kept</summary>
    public static Task RevokeUser(AppDbContext db, Guid user, Guid? kept, CancellationToken ct = default)
    {
        var now = Clock.Now();
        return db.Sql.Execute($"update refresh_token set revoked_at = {now} where user_id = {user} and revoked_at is null and ({kept}::uuid is null or family_id <> {kept})", ct);
    }

    /// <summary>The user, locked for the rest of the write</summary>
    public static Task<CustomUser> LockUser(AppDbContext db, Guid id, CancellationToken ct = default) =>
        LockUser(db.Sql, id, ct);

    public static async Task<CustomUser> LockUser(Sql sql, Guid id, CancellationToken ct = default) =>
        (await sql.List<CustomUser>(sql.From<CustomUser>($"t.id = {id}").Push(" for update"), ct)).Single();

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
