using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Warehouses;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Stores;

/// <summary>The stores of a company (03 §5); a store has at least its default warehouse</summary>
public sealed class StoreResource : CrudResource<Store, StoreRequest, StoreResponse>
{
    public override string Route => "/v1/stores";
    public override string Entity => "Store";
    public override string Permission => "stores";

    public override IReadOnlyList<string> Search => ["name", "cnpj", "city"];

    protected override IEnumerable<ResourceField<Store>> ListFields =>
    [
        ResourceField<Store>.Of("name", e => e.Name),
        ResourceField<Store>.Of("cnpj", e => e.Cnpj),
        ResourceField<Store>.Of("openingHours", e => e.OpeningHours),
        ResourceField<Store>.Of("stateRegistration", e => e.StateRegistration),
        ResourceField<Store>.Of("email", e => e.Email),
        ResourceField<Store>.Of("phone", e => e.Phone),
        ResourceField<Store>.Of("zipCode", e => e.ZipCode),
        ResourceField<Store>.Of("street", e => e.Street),
        ResourceField<Store>.Of("number", e => e.Number),
        ResourceField<Store>.Of("complement", e => e.Complement),
        ResourceField<Store>.Of("district", e => e.District),
        ResourceField<Store>.Of("city", e => e.City),
        ResourceField<Store>.Of("cityIbgeCode", e => e.CityIbgeCode),
        ResourceField<Store>.Of("state", e => e.State),
        ResourceField<Store>.Of("isHeadquarters", e => e.IsHeadquarters),
    ];

    public override StoreResponse ToResponse(Store e) => View(Snap(e));

    private static StoreSnapshot Snap(Store e) => new(e.Id, e.Name, e.Cnpj, e.OpeningHours, e.StateRegistration, e.Email,
        e.Phone, e.ZipCode, e.Street, e.Number, e.Complement, e.District, e.City, e.CityIbgeCode, e.State, e.IsHeadquarters,
        e.ImagePath);

    private static StoreResponse View(StoreSnapshot s) => new(s.Id, s.Name, s.Cnpj, s.OpeningHours, s.StateRegistration, s.Email,
        s.Phone, s.ZipCode, s.Street, s.Number, s.Complement, s.District, s.City, s.CityIbgeCode, s.State, s.IsHeadquarters,
        ImageUrls.Current?.Url(s.ImagePath), ImageUrls.Current?.ThumbnailUrl(s.ImagePath));

    public override object Snapshot(Store e) => Snap(e);

    public override object FromHistory(JsonNode data) => View(data.Deserialize<StoreSnapshot>(JsonConventions.Options)!);

    public override StoreRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize<StoreRequest>(JsonConventions.Options)!;
        request.RestoredImagePath = (string?)data["imagePath"];
        return request;
    }

    public override void Apply(StoreRequest r, Store e, CrudContext context)
    {
        if (r.RestoredImagePath is { } image)
        {
            e.ImagePath = image;
        }
        e.Name = r.Name!;
        e.Cnpj = r.Cnpj;
        e.OpeningHours = r.OpeningHours;
        e.StateRegistration = r.StateRegistration;
        e.Email = r.Email;
        e.Phone = r.Phone;
        e.ZipCode = r.ZipCode;
        e.Street = r.Street;
        e.Number = r.Number;
        e.Complement = r.Complement;
        e.District = r.District;
        e.City = r.City;
        e.CityIbgeCode = r.CityIbgeCode;
        e.State = r.State;
        // A PUT without the mark (a client older than it) keeps it
        if (r.IsHeadquarters is { } headquarters)
        {
            e.IsHeadquarters = headquarters;
        }
    }

    /// <summary>
    /// A branch may have its own CNPJ; when given, it must be valid. The headquarters is one: a
    /// store marked as it takes the mark off the one that had it
    /// </summary>
    public override async Task Validate(CrudContext context, Store record, Store? existing)
    {
        if (record.Cnpj is { } cnpj && !Common.Validation.Cnpj.IsValid(cnpj))
        {
            throw Problem.Invalid("cnpj", "CNPJ inválido.").ToException();
        }
        if (record.IsHeadquarters)
        {
            await context.Db.Stores.Where(s => s.IsHeadquarters && s.Id != record.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsHeadquarters, false));
        }
    }

    /// <summary>
    /// A new or restored store must fit the plan (docs/10 §3.3), and gets its default warehouse
    /// when it has none
    /// </summary>
    public override async Task AfterCreate(CrudContext context, Store store)
    {
        var db = context.Db;
        await Billing.Subscriptions.CheckStores(db, context.Caller.Company());
        if (await db.Warehouses.AnyAsync(w => w.StoreId == store.Id))
        {
            return;
        }
        var warehouse = new Warehouse
        {
            Id = Common.Ids.New(), StoreId = store.Id, Code = await WarehouseResource.NextCode(db), Name = "Principal",
            IsDefault = true, AllowSale = true, Active = true,
        };
        db.Warehouses.Add(warehouse);
        await db.SaveChangesAsync();
        context.Trail.Record("Warehouse", warehouse.Id, RevType.Create, WarehouseResource.View(warehouse));
    }

    /// <summary>The warehouses go with the store, when they never had stock (the FKs keep the others: 409)</summary>
    public override async Task BeforeDelete(CrudContext context, Store store)
    {
        var db = context.Db;
        foreach (var warehouse in await db.Warehouses.Where(w => w.StoreId == store.Id).OrderBy(w => w.Id).ToListAsync())
        {
            db.Warehouses.Remove(warehouse);
            context.Trail.Record("Warehouse", warehouse.Id, RevType.Delete, WarehouseResource.View(warehouse));
        }
        await db.SaveChangesAsync();
    }
}
