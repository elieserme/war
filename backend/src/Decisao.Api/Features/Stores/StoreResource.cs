using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Warehouses;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Stores;

/// <summary>The stores of a company (03 §5); a store has at least its default warehouse</summary>
public sealed class StoreResource : CrudResource<Store, StoreRequest, StoreResponse>
{
    public override string Route => "/v1/stores";
    public override string Entity => "Store";
    public override string Permission => "stores";

    protected override IEnumerable<ResourceField<Store>> ListFields =>
    [
        ResourceField<Store>.Of("name", e => e.Name),
        ResourceField<Store>.Of("cnpj", e => e.Cnpj),
    ];

    public override StoreResponse ToResponse(Store e) => new(e.Id, e.Name, e.Cnpj);

    public override void Apply(StoreRequest r, Store e, CrudContext context)
    {
        e.Name = r.Name!;
        e.Cnpj = r.Cnpj;
    }

    /// <summary>A branch may have its own CNPJ; when given, it must be valid</summary>
    public override Task Validate(CrudContext context, Store record, Store? existing)
    {
        if (record.Cnpj is { } cnpj && !Common.Validation.Cnpj.IsValid(cnpj))
        {
            throw Problem.Invalid("cnpj", "CNPJ inválido.").ToException();
        }
        return Task.CompletedTask;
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
