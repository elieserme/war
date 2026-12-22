using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

/// <summary>Carries a commercial failure to the request boundary so uncommitted writes can be rolled back.</summary>
internal sealed class CatalogError(IResult result) : Exception
{
    public IResult Result { get; } = result;
}

/// <summary>Shares the request database, store grants and permissions across the commercial partial classes.</summary>
internal sealed partial class CatalogService(AppDbContext db, HttpContext http, Func<string, bool> can,
    IQueryable<Store> stores, bool allStores, IDataProtectionProvider protection)
{
    private CancellationToken Ct => http.RequestAborted;
    private Guid Tenant => db.Scope.TenantId;
    private Guid Company => db.Scope.CompanyId;
    private bool Costs => can("products.view_cost");
    /// <summary>Builds a commercial error response with a stable client code.</summary>
    private static CatalogError Problem(int status, string code) => new(Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code }));
    /// <summary>Identifies a field that failed commercial validation.</summary>
    private static CatalogError Invalid(string field) => new(Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = ["Valor inválido."] }, statusCode: 422,
        extensions: new Dictionary<string, object?> { ["code"] = "validation_error" }));
    /// <summary>Signals that the requested entity is unavailable in this scope.</summary>
    private static CatalogError Missing() => Problem(404, "not_found");
    /// <summary>Enforces a commercial permission before accessing the resource.</summary>
    private void Require(string permission)
    {
        if (!can(permission)) throw Problem(403, "forbidden");
    }

    // Allocate change positions only after serializing writers for this company.
    /// <summary>Serializes changes that share a commercial lock key.</summary>
    private Task Lock() => LockCompany(db,Company,Ct);
    /// <summary>Protects company-wide invariants against concurrent catalog changes.</summary>
    internal static Task LockCompany(AppDbContext context, Guid companyId, CancellationToken ct) =>
        context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({companyId.ToString()}, 73))",ct);

    /// <summary>Starts a scoped query for the requested catalog entity.</summary>
    private IQueryable<T> Rows<T>() where T : CatalogRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company && !x.Deleted);

    /// <summary>Filters prices according to the caller's access.</summary>
    private IQueryable<Price> VisiblePrices() => Rows<Price>()
        .Where(p => p.StoreId == null || stores.Any(s => s.Id == p.StoreId));

    /// <summary>Restricts catalog records to those visible to the current actor.</summary>
    private IQueryable<T> Visible<T>() where T : CatalogRow => typeof(T) == typeof(Price)
        ? (IQueryable<T>)VisiblePrices() : Rows<T>();

    /// <summary>Resolves a required entity within the current catalog scope.</summary>
    private async Task<T> Find<T>(Guid id) where T : CatalogRow =>
        await Visible<T>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();

    /// <summary>Provides the initial units needed by a new catalog.</summary>
    internal void SeedUnits()
    {
        (string Code, string Description, int Scale)[] seed =
        [
            ("UN", "Unidade", 0), ("KG", "Quilograma", 3), ("G", "Grama", 0), ("L", "Litro", 3),
            ("ML", "Mililitro", 0), ("M", "Metro", 2), ("M2", "Metro quadrado", 2), ("CX", "Caixa", 0),
            ("PC", "Peça", 0), ("PAR", "Par", 0), ("HR", "Hora", 2)
        ];
        foreach (var item in seed) Add(new Unit { Code = item.Code, Description = item.Description, Decimals = item.Scale });
    }

    /// <summary>Tracks a new entity in the commercial unit of work.</summary>
    private T Add<T>(T item) where T : CatalogRow
    {
        if (item.Id == Guid.Empty) item.Id = Ids.New();
        item.TenantId = Tenant;
        item.CompanyId = Company;
        db.Add(item);
        return item;
    }

    /// <summary>Reads a catalog resource through its visibility rules.</summary>
    internal async Task<IResult> Get<T>(Guid id, string permission) where T : CatalogRow
    {
        Require(permission + ".read");
        var row = CatalogWire.Render(await Find<T>(id), Costs);
        if (typeof(T) == typeof(Product)) await ProjectCosts([row]);
        return Results.Ok(row);
    }

    /// <summary>Validates and persists a catalog change through the shared write path.</summary>
    internal async Task<IResult> Write<T>(T input, Guid? id, string permission) where T : CatalogRow
    {
        Require(permission + (id.HasValue ? ".update" : ".create"));
        if (input.Id != Guid.Empty && (id.HasValue ? input.Id != id : !Ids.IsV7(input.Id))) throw Invalid("id");
        var peers = typeof(T) == typeof(Partner) ? await LockPartnerCatalog() : null;
        if (peers == null) await Lock();
        var previous = id.HasValue ? await Find<T>(id.Value) : null;
        if (id == null && input.Id != Guid.Empty)
        {
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));
            var existing = await Visible<T>().SingleOrDefaultAsync(x => x.Id == input.Id, Ct);
            if (existing != null)
            {
                if (existing.CreateHash != hash) throw Problem(409, "operation_conflict");
                return Results.Ok(CatalogWire.Render(existing, Costs));
            }
            input.CreateHash = hash;
        }
        input.Id = id ?? (input.Id == Guid.Empty ? Ids.New() : input.Id);
        await Validate(input, previous);
        if (previous == null) Add(input);
        else
        {
            input.TenantId = Tenant;
            input.CompanyId = Company;
            input.Version = previous.Version;
            input.CreateHash = previous.CreateHash;
            db.Entry(previous).CurrentValues.SetValues(input);
        }
        if (input is Partner partner)
            foreach (var peer in peers!)
                await InPartnerCompany(peer, target => PublishPartner(target, partner, previous == null));
        return Results.Json(CatalogWire.Render(input, Costs), statusCode: id == null ? 201 : 200);
    }
}
