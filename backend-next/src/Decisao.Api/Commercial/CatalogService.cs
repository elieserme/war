using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed class CatalogError(IResult result) : Exception
{
    public IResult Result { get; } = result;
}

internal sealed partial class CatalogService(AppDbContext db, HttpContext http, Func<string, bool> can,
    IQueryable<Store> stores, bool allStores, IDataProtectionProvider protection)
{
    private CancellationToken Ct => http.RequestAborted;
    private Guid Tenant => db.Scope.TenantId;
    private Guid Company => db.Scope.CompanyId;
    private bool Costs => can("products.view_cost");
    private static CatalogError Problem(int status, string code) => new(Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code }));
    private static CatalogError Invalid(string field) => new(Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = ["Valor inválido."] }, statusCode: 422,
        extensions: new Dictionary<string, object?> { ["code"] = "validation_error" }));
    private static CatalogError Missing() => Problem(404, "not_found");
    private void Require(string permission)
    {
        if (!can(permission)) throw Problem(403, "forbidden");
    }

    // Allocate change positions only after serializing writers for this company.
    private Task Lock() => LockCompany(db,Company,Ct);
    internal static Task LockCompany(AppDbContext context, Guid companyId, CancellationToken ct) =>
        context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({companyId.ToString()}, 73))",ct);

    private IQueryable<T> Rows<T>() where T : CatalogRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company && !x.Deleted);

    private IQueryable<Price> VisiblePrices() => Rows<Price>()
        .Where(p => p.StoreId == null || stores.Any(s => s.Id == p.StoreId));

    private IQueryable<T> Visible<T>() where T : CatalogRow => typeof(T) == typeof(Price)
        ? (IQueryable<T>)VisiblePrices() : Rows<T>();

    private async Task<T> Find<T>(Guid id) where T : CatalogRow =>
        await Visible<T>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();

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

    private T Add<T>(T item) where T : CatalogRow
    {
        if (item.Id == Guid.Empty) item.Id = Ids.New();
        item.TenantId = Tenant;
        item.CompanyId = Company;
        db.Add(item);
        return item;
    }

    internal async Task<IResult> Get<T>(Guid id, string permission) where T : CatalogRow
    {
        Require(permission + ".read");
        var row = CatalogWire.Render(await Find<T>(id), Costs);
        if (typeof(T) == typeof(Product)) await ProjectCosts([row]);
        return Results.Ok(row);
    }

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
