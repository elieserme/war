using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

/// <summary>Carries a commercial failure to the request boundary so uncommitted writes can be rolled back.</summary>
internal sealed class CatalogError(IResult result) : Exception
{
    public IResult Result { get; } = result;
}

internal sealed record CommercialContext(AppDbContext Db, HttpContext Http, Func<string, bool> Can,
    IQueryable<Store> Stores, bool AllStores, IDataProtectionProvider Protection);

internal abstract partial class CommercialService(CommercialContext context)
{
    protected AppDbContext db => context.Db;
    protected HttpContext http => context.Http;
    protected Func<string, bool> can => context.Can;
    protected IQueryable<Store> stores => context.Stores;
    protected bool allStores => context.AllStores;
    protected IDataProtectionProvider protection => context.Protection;
    protected CancellationToken Ct => http.RequestAborted;
    protected Guid Tenant => db.Scope.TenantId;
    protected Guid Company => db.Scope.CompanyId;
    protected bool Costs => can("products.view_cost");

    /// <summary>Builds a commercial error response with a stable client code.</summary>
    protected static CatalogError Problem(int status, string code) => new(Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code }));

    /// <summary>Identifies a field that failed commercial validation.</summary>
    protected static CatalogError Invalid(string field) => new(Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = ["Valor inválido."] }, statusCode: 422,
        extensions: new Dictionary<string, object?> { ["code"] = "validation_error" }));

    /// <summary>Signals that the requested entity is unavailable in this scope.</summary>
    protected static CatalogError Missing() => Problem(404, "not_found");

    /// <summary>Enforces a commercial permission before accessing the resource.</summary>
    protected void Require(string permission)
    {
        if (!can(permission)) throw Problem(403, "forbidden");
    }

    /// <summary>Serializes changes that share a commercial lock key.</summary>
    protected Task Lock() => LockCompany(db,Company,Ct);

    /// <summary>Protects company-wide invariants against concurrent catalog changes.</summary>
    internal static Task LockCompany(AppDbContext context, Guid companyId, CancellationToken ct) =>
        context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({companyId.ToString()}, 73))",ct);

    /// <summary>Normalizes a required text field and enforces its length bound.</summary>
    protected static string Text(string? value, string field = "name", int max = 255) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > max ? throw Invalid(field) : value.Trim();

    /// <summary>Checks decimal precision before storing the supplied number.</summary>
    protected static void Number(decimal? value, string field, int scale = 2)
    {
        if (value is decimal n && (n < 0 || n >= 100000000000000m || decimal.Round(n, scale) != n))
            throw Invalid(field);
    }

    /// <summary>Keeps the client's UUID v7 or allocates one for a new child row.</summary>
    protected static Guid Child(Guid id) => id == Guid.Empty ? Ids.New() : Ids.IsV7(id) ? id : throw Invalid("id");

    /// <summary>Reports a commercial state conflict with a stable error code.</summary>
    protected static CatalogError Conflict(string code = "invalid_status") => Problem(409, code);

    /// <summary>Reads the first query-string value without supplying a default.</summary>
    protected string? Query(string key) => http.Request.Query[key].FirstOrDefault();

    /// <summary>Parses an optional UUID filter and rejects malformed values instead of widening the query.</summary>
    protected Guid? Filter(string key) => Query(key) is not string raw ? null :
        Guid.TryParse(raw, out var id) ? id : throw Problem(400, "bad_request");

    /// <summary>Stores the operation snapshot as JSON.</summary>
    protected static string Serialize<T>(T value) => JsonSerializer.Serialize(value);

    /// <summary>Rehydrates an array from a persisted snapshot.</summary>
    protected static T[] Parse<T>(string value) => JsonSerializer.Deserialize<T[]>(value)!;

    protected static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Sao_Paulo"));

    /// <summary>Identifies repeated sale requests and detects changes to their payload.</summary>
    protected static string SalesHash<T>(T input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));

    /// <summary>Rounds to cents using midpoint-to-even and formats the wire value.</summary>
    protected static string Money(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven)
        .ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Rounds an amount to monetary precision.</summary>
    protected static decimal Cents(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    // Round cumulative shares so even a large number of small items conserves the exact total.
    /// <summary>Distributes an amount across lines while preserving the total in cents.</summary>
    protected static decimal[] Shares(decimal amount, decimal[] weights)
    {
        var sum = weights.Sum();
        if (sum == 0 && amount > 0) throw Invalid("total");
        decimal prior = 0, cumulative = 0;
        return weights.Select(weight =>
        {
            cumulative += weight;
            var target = cumulative == sum ? amount : Cents(amount * cumulative / sum);
            var share = target - prior;
            prior = target;
            return share;
        }).ToArray();
    }
}
