using Decisao.Domain.Inventory;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Checks catalog dependencies before removing a record.</summary>
    internal async Task<IResult> Remove<T>(Guid id, string permission) where T : CatalogRow
    {
        Require(permission + ".delete");
        if (typeof(T) != typeof(Partner)) await Lock();
        else if ((await LockPartnerCatalog()).Length > 0) throw Problem(409, "in_use");
        var row = await Find<T>(id);
        var used = row switch
        {
            PaymentTerm => await Finance<WorkOrder>().AnyAsync(x => x.PaymentTermId == id && x.Status != "cancelled" && x.Status != "delivered", Ct) ||
                await Rows<Partner>().AnyAsync(x => x.DefaultPaymentTermId == id, Ct) ||
                await Purchases<Purchase>().AnyAsync(x => x.PaymentTermId == id && x.Status == "draft", Ct),
            Partner => await Finance<WorkOrder>().AnyAsync(x => x.CustomerId == id && x.Status != "cancelled" && x.Status != "delivered", Ct) ||
                await Purchases<Purchase>().AnyAsync(x => x.SupplierId == id, Ct),
            Package when await Purchases<SupplierCode>().AnyAsync(x => x.PackageId == id, Ct) => true,
            Unit => await Rows<Package>().AnyAsync(p => p.UnitId == id, Ct),
            Category => await Rows<Category>().AnyAsync(c => c.ParentId == id, Ct) ||
                await Rows<Product>().AnyAsync(p => p.CategoryId == id, Ct),
            Color => await Rows<Variant>().AnyAsync(v => v.ColorId == id, Ct),
            Size => await Rows<Variant>().AnyAsync(v => v.SizeId == id, Ct),
            Brand => await Rows<Product>().AnyAsync(p => p.BrandId == id, Ct),
            PriceList => !allStores || await Rows<Price>().AnyAsync(p => p.PriceListId == id, Ct),
            Price price => !allStores && price.StoreId == null,
            Barcode code => code.Primary,
            Package pack => pack.IsBase || await PackageUsed(id),
            Variant v => v.IsDefault || await VariantUsed(v),
            Product => await ProductUsed(id),
            _ => false
        };
        if (used) throw Problem(409, "in_use");
        row.Deleted = true;
        return Results.NoContent();
    }

    /// <summary>Checks whether a package is already referenced by business records.</summary>
    private async Task<bool> PackageUsed(Guid id) =>
        await Rows<Price>().AnyAsync(p => p.PackageId == id, Ct) ||
        await Rows<Barcode>().AnyAsync(b => b.PackageId == id && !b.Primary, Ct);

    /// <summary>Checks whether a variant has dependent business records.</summary>
    private async Task<bool> VariantUsed(Variant variant)
    {
        if (await db.Set<StockBalance>().AnyAsync(x => x.TenantId == Tenant && x.CompanyId == Company && x.VariantId == variant.Id, Ct)) return true;
        if (await Rows<Package>().AnyAsync(x => x.VariantId == variant.Id && !x.IsBase, Ct)) return true;
        var pack = await Rows<Package>().SingleAsync(x => x.VariantId == variant.Id && x.IsBase, Ct);
        if (await PackageUsed(pack.Id)) return true;
        var code = await Rows<Barcode>().SingleOrDefaultAsync(x => x.PackageId == pack.Id && x.Primary, Ct);
        if (code != null) code.Deleted = true;
        pack.Deleted = true;
        return false;
    }

    /// <summary>Checks whether the product can be removed without orphaning references.</summary>
    private async Task<bool> ProductUsed(Guid id)
    {
        if (await Rows<Variant>().AnyAsync(x => x.ProductId == id && !x.IsDefault, Ct)) return true;
        var variant = await Rows<Variant>().SingleAsync(x => x.ProductId == id && x.IsDefault, Ct);
        if (await VariantUsed(variant)) return true;
        variant.Deleted = true;
        return false;
    }
}
