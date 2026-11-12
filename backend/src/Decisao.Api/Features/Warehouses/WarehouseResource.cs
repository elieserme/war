using System.Globalization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Warehouses;

/// <summary>The warehouses of the stores (03 §6): one default per store</summary>
public sealed class WarehouseResource : CrudResource<Warehouse, WarehouseRequest, WarehouseResponse>
{
    public override string Route => "/v1/warehouses";
    public override string Entity => "Warehouse";
    public override string Permission => "warehouses";
    public override IReadOnlyList<string> Search => ["code", "name"];

    protected override IEnumerable<ResourceField<Warehouse>> ListFields =>
    [
        ResourceField<Warehouse>.Of("storeId", e => e.StoreId),
        ResourceField<Warehouse>.Of("code", e => e.Code),
        ResourceField<Warehouse>.Of("name", e => e.Name),
        ResourceField<Warehouse>.Of("isDefault", e => e.IsDefault),
        ResourceField<Warehouse>.Of("allowSale", e => e.AllowSale),
        ResourceField<Warehouse>.Of("active", e => e.Active),
    ];

    public static WarehouseResponse View(Warehouse e) => new(e.Id, e.StoreId, e.Code, e.Name, e.IsDefault, e.AllowSale, e.Active);

    public override WarehouseResponse ToResponse(Warehouse e) => View(e);

    public override void Apply(WarehouseRequest r, Warehouse e, CrudContext context)
    {
        e.StoreId = r.StoreId!.Value;
        e.Code = r.Code!;
        e.Name = r.Name!;
        e.IsDefault = r.IsDefault;
        e.AllowSale = r.AllowSale;
        e.Active = r.Active;
    }

    /// <summary>D01, D02, ...: the first code no warehouse of the company uses</summary>
    public static async Task<string> NextCode(AppDbContext db)
    {
        var used = (await db.Warehouses.Select(w => w.Code).ToListAsync()).ToHashSet();
        for (var n = 1; ; n++)
        {
            var code = "D" + n.ToString("00", CultureInfo.InvariantCulture);
            if (!used.Contains(code))
            {
                return code;
            }
        }
    }

    /// <summary>The store exists; a new default replaces the previous one of the store</summary>
    public override async Task Validate(CrudContext context, Warehouse record, Warehouse? existing)
    {
        var db = context.Db;
        if (!await db.Stores.AnyAsync(s => s.Id == record.StoreId))
        {
            throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
        }
        if (existing is { IsDefault: true } && !record.IsDefault)
        {
            throw Problem.Invalid("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.").ToException();
        }
        if (!record.IsDefault)
        {
            return;
        }
        var others = await db.Warehouses.Where(w => w.StoreId == record.StoreId && w.IsDefault && w.Id != record.Id)
            .OrderBy(w => w.Id).ToListAsync();
        foreach (var other in others)
        {
            other.IsDefault = false;
            context.Trail.Record(Entity, other.Id, RevType.Update, View(other));
        }
        // The old default is unset before the new one is set (the unique index of the default)
        await db.SaveChangesAsync();
    }

    /// <summary>Never the default, nor one with stock; one with movements is kept by the FKs (409)</summary>
    public override async Task BeforeDelete(CrudContext context, Warehouse record)
    {
        if (record.IsDefault)
        {
            throw Problem.Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.").ToException();
        }
        if (await context.Db.StockBalances.AnyAsync(b => b.WarehouseId == record.Id && b.Quantity != 0))
        {
            throw Problem.Conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.").ToException();
        }
    }
}
