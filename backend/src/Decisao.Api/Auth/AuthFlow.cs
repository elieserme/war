using Decisao.Api.Fiscal;
using Decisao.Api.Commercial;
using System.Security.Cryptography;
using System.Text;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Auth.Me;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Decisao.Api.Auth;

/// <summary>Resolves the authenticated user, membership and store grants for one HTTP transaction. The partial files share this state.</summary>
internal sealed partial class AuthFlow(NpgsqlDataSource source, SymmetricSecurityKey signing,
    PasswordHasher<Account> passwords, IDataProtectionProvider protection, MailProtection mail, TimeProvider clock)
{
    /// <summary>Requires an active owner in both companies before initiating partner sharing.</summary>
    internal Task<IResult> SharePartners(string document)
    {
        var target = choices.SingleOrDefault(x => x.Document == document && x.Active &&
            x.TenantId == membership.TenantId && x.CompanyId != membership.CompanyId);
        if (target == null || !membership.Roles.Contains("owner") || !target.Roles.Contains("owner"))
            return Task.FromResult<IResult>(Forbidden());
        return Commercial.Catalog.SharePartners(target.CompanyId);
    }

    internal FiscalServices Fiscal => new(new(db, company, AllowedStores(), Can, requestContext, clock));
    private CommercialServices? commercial;
    internal CommercialServices Commercial => commercial ??= new(new CommercialContext(
        db, requestContext, Can, AllowedStores(), membership.AllStores, protection, clock));
    private AppDbContext db = null!;
    private Account user = null!;
    private CompanyUser membership = null!;
    private Company company = null!;
    private CompanyUser[] choices = [];
    private LoginSession session = null!;
    private HttpContext requestContext = null!;
    private CancellationToken ct;
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    /// <summary>Generates an opaque credential for a new grant.</summary>
    private static string Token() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    /// <summary>Derives the lookup value stored instead of the raw credential.</summary>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    /// <summary>Preserves the machine-readable identity error code in the HTTP problem.</summary>
    private static IResult Error(int status, string code) => ApiProblem.Create(status, code);
    /// <summary>Identifies a rejected input field for the client.</summary>
    private static IResult Invalid(string field, string message = "Valor inválido.") =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] },
            statusCode: 422, extensions: new Dictionary<string, object?> { ["code"] = "validation_error" });
    /// <summary>Reports a failed authentication without disclosing which credential failed.</summary>
    private static IResult Denied() => Error(401, "invalid_credentials");
    /// <summary>Rejects an operation outside the authenticated user's authority.</summary>
    private static IResult Forbidden() => Error(403, "membership_inactive");

    /// <summary>Runs the identity operation inside its database boundary.</summary>
    internal async Task<object?> Run(HttpContext http, Func<ValueTask<object?>> next)
    {
        requestContext = http;
        ct = http.RequestAborted;
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(source).Options, new(Guid.Empty, Guid.Empty, Guid.Empty, Ids.New()));
        db = context;
        var snapshot = HttpMethods.IsGet(http.Request.Method) || http.Request.Path.StartsWithSegments("/v1/prices/quote");
        await using var tx = await db.Database.BeginTransactionAsync(snapshot
            ? System.Data.IsolationLevel.RepeatableRead : System.Data.IsolationLevel.ReadCommitted, ct);
        try
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                if (!Guid.TryParse(http.User.FindFirst("sid")?.Value, out var sid) ||
                    !Guid.TryParse(http.User.FindFirst("sub")?.Value, out var actor)) return Error(401, "token_invalid");
                await Actor(actor);
                if (!await Resume(db.Set<LoginSession>().Where(x => x.Id == sid && x.UserId == actor)))
                    return Error(401, "invalid_session");
                if (!HttpMethods.IsGet(http.Request.Method) &&
                    http.GetEndpoint()?.Metadata.GetMetadata<AllowedDuringBillingHold>() == null &&
                    (await BillingState()).Blocked)
                    return Error(423, "billing_read_only");
            }
            // These reads can release expired holds, so they still need the scoped transaction.
            if (HttpMethods.IsGet(http.Request.Method) && (http.Request.Path.StartsWithSegments("/v1/stock") ||
                http.Request.Path.StartsWithSegments("/v1/sync/changes") ||
                http.Request.Path.StartsWithSegments("/v1/products")))
                await Commercial.Inventory.RefreshHolds();
            var result = await next();
            // Authentication failures can update lockout counters. Other failed requests leave the transaction uncommitted.
            if (result is IStatusCodeHttpResult { StatusCode: >= 400 } && !http.Request.Path.StartsWithSegments("/v1/auth"))
                return result;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (CatalogError error) { return error.Result; }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "P7003" })
        { return Error(409, "store_limit_reached"); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "P7002" })
        { return Error(409, "user_limit_reached"); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "P7001" })
        { return Error(409, "period_closed"); }
        catch (Exception e) when (e.GetBaseException() is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
        { return Error(409, "retry_transaction"); }
        catch (DbUpdateConcurrencyException e)
        { return ConcurrencyError(e.Entries.Select(entry => entry.Entity)); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" } pg)
        {
            return Error(409, pg.ConstraintName switch
            {
                "IX_account_email" => "email_already_registered",
                "IX_company_document" => "company_already_registered",
                _ => "conflict"
            });
        }
    }

    internal static IResult ConcurrencyError(IEnumerable<object> entries) =>
        entries.Any(entity => entity is LoginSession or Account)
            ? Error(401, "invalid_session") : Error(409, "retry_transaction");

    /// <summary>Binds subsequent database work to the signed-in user.</summary>
    private Task BindActor() => Actor(user.Id);
    /// <summary>Sets the actor context used by database policies.</summary>
    private Task Actor(Guid actor) => db.Database.ExecuteSqlAsync(
        $"SELECT set_config('app.actor_id', {actor.ToString()}, true)", ct);

    /// <summary>Sets the selected company context before loading company data.</summary>
    private async Task BindCompany(CompanyUser link)
    {
        membership = link;
        db.SelectScope(new(link.TenantId, link.CompanyId, user.Id, db.Scope.CorrelationId));
        await db.Database.ExecuteSqlAsync($"""
            SELECT set_config('app.tenant_id', {link.TenantId.ToString()}, true),
                   set_config('app.company_id', {link.CompanyId.ToString()}, true)
            """, ct);
    }

    /// <summary>Loads memberships available for company selection.</summary>
    private async Task LoadChoices()
    {
        await BindActor();
        choices = await (from link in db.Set<CompanyUser>()
                         join tenant in db.Set<TenantUser>() on new { link.UserId, link.TenantId }
                            equals new { tenant.UserId, tenant.TenantId }
                         where link.UserId == user.Id && link.Active && tenant.Active
                         orderby link.Document
                         select link).ToArrayAsync(ct);
    }

    /// <summary>Resolves the requested membership and establishes its company context.</summary>
    private async Task<bool> Select(CompanyUser? link)
    {
        if (link is null) return false;
        await BindCompany(link);
        var current = await db.Companies.SingleOrDefaultAsync(c => c.Document == link.Document, ct);
        if (current is null) return false;
        company = current;
        await LoadRoles();
        return true;
    }

    /// <summary>Restores the identity context from an existing session.</summary>
    private async Task<bool> Resume(IQueryable<LoginSession> query)
    {
        var current = await query.SingleOrDefaultAsync(x => !x.Revoked && x.Expires > UtcNow, ct);
        if (current is null) return false;
        if (!HttpMethods.IsGet(requestContext.Request.Method) &&
            (requestContext.Request.Path.StartsWithSegments("/v1/users") || requestContext.Request.Path.StartsWithSegments("/v1/roles")))
            await LockDirectory(current.CompanyId);
        session = current;
        user = await db.Set<Account>().SingleAsync(x => x.Id == current.UserId, ct);
        await LoadChoices();
        return await Select(choices.SingleOrDefault(x =>
            x.TenantId == current.TenantId && x.CompanyId == current.CompanyId &&
            !(x.InvalidBefore > current.StartedAt)));
    }

    private string[] Permissions => membership.Roles.Contains("owner")
        ? ["*"]
        : roles.Where(r => membership.Roles.Contains(r.Code)).SelectMany(r => r.PermissionCodes)
            .Concat(membership.Permissions).Where(Catalog.IsKnown).Distinct().Order().ToArray();

    private UserView User => new(user.Id, user.Name, user.Email, user.Phone, user.Locale,
        user.EnabledAt.HasValue, null, null);
    private CompanyView Company => new(company.Document, company.Document, company.LegalName,
        membership.TradeName, null, null);
    private CompanyChoice[] Companies => choices.Select(x =>
        new CompanyChoice(x.Document, x.Document, x.TradeName, x.Roles)).ToArray();

    /// <summary>Restricts the store query to the membership's grants.</summary>
    private IQueryable<Store> AllowedStores() => membership.AllStores ? db.Stores :
        db.Stores.Where(s => db.Set<StoreUser>().Any(x => x.UserId == user.Id &&
            x.TenantId == s.TenantId && x.CompanyId == s.CompanyId && x.StoreId == s.Id && !x.Disabled));

    /// <summary>Materializes store identifiers for the session contract.</summary>
    private Task<Guid[]> StoreIds() => AllowedStores().OrderBy(s => s.Id).Select(s => s.Id).ToArrayAsync(ct);

    /// <summary>Builds the current identity response from the selected membership.</summary>
    internal async Task<IResult> Me() => Results.Ok(new MeResponse(User, Company,
        membership.Roles, Permissions, await StoreIds(), Companies));

    /// <summary>Returns the stores available in the selected company.</summary>
    internal async Task<IResult> Stores() => (membership.Roles.Contains("owner") || Permissions.Contains("stores.read"))
        ? Page(await AllowedStores().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, active = true }).ToArrayAsync(ct))
        : Error(403, "permission_denied");

    /// <summary>Changes the active company only through an available membership.</summary>
    internal async Task<IResult> Switch(Selection request)
    {
        if (string.IsNullOrWhiteSpace(request.TenantId)) return Invalid("tenantId");
        var doc = Cnpj.Normalize(request.TenantId ?? "");
        if (!await Select(choices.SingleOrDefault(x => x.Document == doc))) return Forbidden();
        session.Revoked = true;
        return await Issue();
    }
}
