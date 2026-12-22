using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal static class PurchasingModel
{
    /// <summary>Maps purchase orders, receipts and supplier documents.</summary>
    internal static void Configure(ModelBuilder model)
    {
        // Applies the shared purchasing keys and scope conventions.
        EntityTypeBuilder<T> Row<T>(string name) where T : PurchaseRow
        {
            var b = model.Entity<T>();
            b.ToTable(name, "purchasing");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            return b;
        }
        // Constrains purchasing relationships to their owning scope.
        void Ref<T,U>(EntityTypeBuilder<T> child, string column) where T : PurchaseRow where U : class =>
            child.HasOne<U>().WithMany().HasForeignKey("TenantId", "CompanyId", column).OnDelete(DeleteBehavior.Restrict);

        var doc = Row<Purchase>("document");
        doc.HasOne<Warehouse>().WithMany().HasForeignKey("TenantId", "CompanyId", "StoreId", "WarehouseId")
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        Ref<Purchase, Partner>(doc, "SupplierId");
        Ref<Purchase, Purchase>(doc, "OriginId");
        Ref<Purchase, PaymentTerm>(doc, "PaymentTermId");
        Ref<Purchase, PriceList>(doc, "ApprovedPriceListId");
        doc.Property(x => x.Lines).HasColumnType("jsonb");
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind, x.Number }).IsUnique();
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.InvoiceKey }).IsUnique().HasFilter("status <> 'cancelled'");
        doc.ToTable(t => t.HasCheckConstraint("ck_purchase_total", "total >= 0 AND total = subtotal - discount_amount + freight_amount + insurance_amount + other_costs"));
        var code = Row<SupplierCode>("supplier_code");
        Ref<SupplierCode, Partner>(code, "SupplierId");
        Ref<SupplierCode, Package>(code, "PackageId");
        code.HasIndex(x => new { x.TenantId, x.CompanyId, x.SupplierId, x.Code }).IsUnique();
        var part = Row<Payable>("payable");
        Ref<Payable, Purchase>(part, "ReceiptId");
        part.HasIndex(x => new { x.TenantId, x.CompanyId, x.ReceiptId, x.Number }).IsUnique();
        part.ToTable(t => t.HasCheckConstraint("ck_payable", "amount > 0 AND paid >= 0 AND credited >= 0 AND paid + credited <= amount AND (NOT cancelled OR paid = 0)"));
        var link = Row<ReceiptAllocation>("receipt_allocation");
        Ref<ReceiptAllocation, Purchase>(link, "ReceiptId");
        Ref<ReceiptAllocation, Purchase>(link, "OrderId");
        link.HasIndex(x => new { x.TenantId, x.CompanyId, x.ReceiptId, x.ReceiptLineId, x.OrderId, x.OrderLineId }).IsUnique();
        link.ToTable(t => t.HasCheckConstraint("ck_allocation", "base_quantity > 0 AND receipt_id <> order_id"));
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "purchasing"))
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if (p.ClrType == typeof(decimal)) { p.SetPrecision(18); p.SetScale(p.Name == "BaseQuantity" ? 4 : 2); }
            }
    }
}
