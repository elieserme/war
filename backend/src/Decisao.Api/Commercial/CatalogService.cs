using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService(CommercialContext context,
    FinanceService financeService) : CommercialService(context)
{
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
