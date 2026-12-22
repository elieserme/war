using System.Net.Mail;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Auth;

internal sealed partial class PlatformAuth
{
    private sealed record NewOperator(string Name, string Email, string Password);

    /// <summary>Maps the endpoints for administering platform operators.</summary>
    private static void MapOperators(WebApplication app)
    {
        var group = app.MapGroup("/v1/platform/accounts").RequireAuthorization(Scheme)
            .AddEndpointFilter(async (ctx, next) =>
            {
                ctx.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(ctx);
            });
        group.MapGet("", (PlatformAuth auth, CancellationToken ct) => auth.Operators(ct));
        group.MapPost("", (NewOperator input, HttpContext http, PlatformAuth auth, CancellationToken ct) =>
            auth.CreateOperator(input, http, ct)).RequireRateLimiting("login");
        group.MapPost("/{id:guid}/block", (Guid id, HttpContext http, PlatformAuth auth, CancellationToken ct) =>
            auth.SetOperatorActive(id, false, http, ct));
        group.MapPost("/{id:guid}/unblock", (Guid id, HttpContext http, PlatformAuth auth, CancellationToken ct) =>
            auth.SetOperatorActive(id, true, http, ct));
    }

    /// <summary>Lists platform accounts separately from tenant memberships.</summary>
    private Task<IResult> Operators(CancellationToken ct) => PlatformIdentity.Run<IResult>(source, async db =>
    {
        var rows = await db.Set<PlatformAccount>().AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Email, x.Name, role = "operator", status = x.Active ? "active" : "blocked",
                partnerId = (Guid?)null, mfaEnabled = x.LastStep >= 0, x.LastLoginAt, x.CreatedAt }).ToListAsync(ct);
        return Results.Ok(rows);
    }, ct);

    /// <summary>Extracts the platform actor identifier from the authenticated principal.</summary>
    private static Guid OperatorId(HttpContext http) => ((PlatformAccount)http.Items[typeof(PlatformAccount)]!).Id;

    /// <summary>Rechecks the operator's active session before a privileged write.</summary>
    private static async Task<bool> StillSignedIn(AppDbContext db, Guid id, HttpContext http, CancellationToken ct)
    {
        var hash = Hash(http.Request.Headers.Authorization.ToString()[7..]);
        var now = DateTime.UtcNow;
        return await db.Set<PlatformSession>().AnyAsync(x => x.AccountId == id && !x.Revoked &&
            x.AccessHash == hash && x.AccessExpiresAt > now && x.ExpiresAt > now, ct);
    }

    /// <summary>Records both the acting and affected platform operators in the audit trail.</summary>
    private static void RecordOperatorAction(AppDbContext db, Guid actor, Guid target, string action)
    {
        db.SelectScope(db.Scope with { ActorId = target });
        db.Add(new PlatformAudit(Ids.New(), target, action, DateTime.UtcNow, actor));
    }

    /// <summary>Creates a platform operator with independent sign-in credentials.</summary>
    private async Task<IResult> CreateOperator(NewOperator input, HttpContext http, CancellationToken ct)
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150 ||
            string.IsNullOrWhiteSpace(email) || email.Length > 254 || !MailAddress.TryCreate(email, out var address) ||
            address.Address != email || string.IsNullOrWhiteSpace(input.Password) || input.Password.Length is < 12 or > 256)
            return Results.Problem(statusCode: 422, detail: "Informe nome, e-mail válido e senha de 12 a 256 caracteres.");
        try
        {
            return await PlatformIdentity.Run<IResult>(source, async db =>
            {
                var actor = OperatorId(http);
                var owner = await db.Set<PlatformAccount>().FromSql(
                    $"SELECT * FROM platform.account WHERE id = {actor} FOR UPDATE").SingleAsync(ct);
                if (!owner.Active || !await StillSignedIn(db, actor, http, ct)) return Denied();
                var account = new PlatformAccount { Name = input.Name.Trim(), Email = email };
                account.PasswordHash = Passwords.HashPassword(account, input.Password);
                db.Add(account);
                RecordOperatorAction(db, actor, account.Id, "operator_created");
                return Results.Json(Profile(account), statusCode: 201);
            }, ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
            { SqlState: "23505", ConstraintName: "IX_account_email1" })
        {
            return Results.Problem(statusCode: 409, detail: "Já existe um operador com esse e-mail.");
        }
    }

    /// <summary>Changes operator availability and prevents self-lockout.</summary>
    private Task<IResult> SetOperatorActive(Guid id, bool active, HttpContext http, CancellationToken ct) =>
        PlatformIdentity.Run<IResult>(source, async db =>
        {
            var actor = OperatorId(http);
            if (actor == id) return Results.Problem(statusCode: 403, detail: "Não é possível alterar a própria situação.");
            // The locked, active actor must remain distinct from the target throughout the transaction.
            var pair = await db.Set<PlatformAccount>().FromSql(
                $"SELECT * FROM platform.account WHERE id = {actor} OR id = {id} ORDER BY id FOR UPDATE").ToListAsync(ct);
            if (!pair.Any(x => x.Id == actor && x.Active) || !await StillSignedIn(db, actor, http, ct)) return Denied();
            var account = pair.SingleOrDefault(x => x.Id == id);
            if (account == null) return Results.NotFound();
            if (account.Active == active) return Results.NoContent();
            account.Active = active;
            account.ChallengeHash = null;
            account.ChallengeExpiresAt = null;
            await RevokeSessions(db, account.Id, ct);
            RecordOperatorAction(db, actor, id, active ? "operator_unblocked" : "operator_blocked");
            return Results.NoContent();
        }, ct);
}
