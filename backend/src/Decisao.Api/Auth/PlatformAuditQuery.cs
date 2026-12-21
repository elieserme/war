using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Auth;

internal static class PlatformAuditQuery
{
    /// <summary>Reads platform audit records under the supplied filters and paging limits.</summary>
    internal static Task<IResult> Read(HttpContext http, NpgsqlDataSource source, string? actorEmail,
        string? accountEmail, string? action, Guid? after, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return PlatformIdentity.Run<IResult>(source, async db =>
        {
            const int size = 20;
            var actor = actorEmail?.Trim().ToLowerInvariant();
            var account = accountEmail?.Trim().ToLowerInvariant();
            var query = from entry in db.Set<PlatformAudit>()
                        join target in db.Set<PlatformAccount>() on entry.AccountId equals target.Id
                        join admin in db.Set<PlatformAccount>() on entry.AdministratorId equals (Guid?)admin.Id into admins
                        from admin in admins.DefaultIfEmpty()
                        select new {
                            entry.Id, entry.CreatedAt, entry.Action, entry.Reason,
                            AccountEmail = target.Email,
                            ActorEmail = entry.AdministratorId != null ? admin.Email :
                                entry.Action == "authentication_failed" || entry.Action == "challenge_created" ||
                                entry.Action == "created" ? null : target.Email
                        };
            if (!string.IsNullOrEmpty(actor)) query = query.Where(x => x.ActorEmail == actor);
            if (!string.IsNullOrEmpty(account)) query = query.Where(x => x.AccountEmail == account);
            if (!string.IsNullOrEmpty(action)) query = query.Where(x => x.Action == action);
            if (after is Guid cursor)
            {
                var last = await query.SingleOrDefaultAsync(x => x.Id == cursor, ct);
                if (last == null) return Results.UnprocessableEntity();
                query = query.Where(x => x.CreatedAt < last.CreatedAt ||
                    (x.CreatedAt == last.CreatedAt && x.Id.CompareTo(last.Id) < 0));
            }
            var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                .Take(size + 1).ToListAsync(ct);
            return Results.Ok(new { items = rows.Take(size), next = rows.Count > size ? rows[size - 1].Id : (Guid?)null });
        }, ct);
    }
}
