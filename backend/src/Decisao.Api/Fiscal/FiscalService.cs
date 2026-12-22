using Decisao.Api.Common.Validation;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record FiscalContext(AppDbContext Db, Company Company, IQueryable<Store> Stores,
    Func<string, bool> Can, HttpContext Http, TimeProvider Clock);

internal abstract class FiscalService(FiscalContext context)
{
    protected DateTimeOffset UtcInstant => context.Clock.GetUtcNow();
    protected DateTime UtcNow => UtcInstant.UtcDateTime;
    protected AppDbContext db => context.Db;
    protected Company company => context.Company;
    protected IQueryable<Store> stores => context.Stores;
    protected Func<string, bool> can => context.Can;
    protected HttpContext http => context.Http;
    protected static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    protected CancellationToken Ct => http.RequestAborted;
    protected Guid Tenant => company.TenantId;
    protected Guid CompanyId => company.Id;
    /// <summary>Preserves the fiscal error code in the HTTP problem.</summary>
    protected static IResult Error(int status, string code) => ApiProblem.Create(status, code);
    /// <summary>Reports that the requested fiscal resource is unavailable.</summary>
    protected static IResult Missing() => Error(404,"fiscal_not_found");
    /// <summary>Restricts fiscal queries to the selected establishment.</summary>
    protected IQueryable<T> Rows<T>(Guid store) where T : EstablishmentRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId && x.StoreId == store);

    /// <summary>Checks establishment access and the required fiscal permission.</summary>
    protected async Task<IResult?> Check(Guid store, string permission)
    {
        if (!can("fiscal." + permission)) return Error(403,"forbidden");
        if (!await stores.AnyAsync(x => x.Id == store,Ct)) return Missing();
        if (permission != "read")
        {
            var scope = $"fiscal:{Tenant}:{CompanyId}:{store}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({scope},0))",Ct);
        }
        return null;
    }

    /// <summary>Projects issuer details without exposing signing material.</summary>
    protected static object View(Issuer x) => new { x.StoreId, x.Cnpj, x.State, x.Municipality, x.Regime,
        x.StateRegistration, x.MunicipalRegistration, x.ServiceProvider, x.Revision };
    /// <summary>Projects the series environment, terminal assignment and numbering position.</summary>
    protected static object View(NumberSeries x) => new { x.Id, x.Environment, x.Model, x.Series, x.TerminalId, x.LastNumber };
    /// <summary>Requires the exact number of ASCII digits for a fiscal code.</summary>
    protected static bool Digits(string? s, int count) => s?.Length == count && s.All(char.IsAsciiDigit);
    /// <summary>Checks the supported operation, regime and jurisdiction combination.</summary>
    protected static bool ValidContext(string operation,string destination,string recipient,string? municipality) =>
        Cnpj.States.Contains(destination) && (recipient is "consumer" or "taxpayer" || operation == "sale" && recipient == "exempt") &&
        (operation == "sale" && municipality == null || operation == "service" && Digits(municipality,7));
}
