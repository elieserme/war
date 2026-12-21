using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal static class ServiceModel
{
    /// <summary>Maps service orders, equipment and evidence records.</summary>
    public static void Configure(ModelBuilder model)
    {
        // Applies shared service record keys and scope conventions.
        EntityTypeBuilder<T> Row<T>(string name) where T : FinanceRow
        {
            var b = model.Entity<T>();
            b.ToTable(name, "service");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            return b;
        }
        // Constrains work order references to their owning scope.
        void Ref<T,U>(string column) where T : FinanceRow where U : class =>
            model.Entity<T>().HasOne<U>().WithMany().HasForeignKey("TenantId", "CompanyId", column).OnDelete(DeleteBehavior.Restrict);
        var asset = Row<ServiceAsset>("asset");
        Ref<ServiceAsset, Partner>("CustomerId");
        asset.HasIndex(x => new { x.TenantId, x.CompanyId, x.CustomerId, x.SerialNumber }).IsUnique();
        asset.HasIndex(x => new { x.TenantId, x.CompanyId, x.CustomerId, x.LicensePlate }).IsUnique();
        var work = Row<WorkOrder>("work_order");
        work.HasOne<Warehouse>().WithMany().HasForeignKey("TenantId","CompanyId","StoreId","WarehouseId")
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        Ref<WorkOrder, Partner>("CustomerId");
        Ref<WorkOrder, PaymentTerm>("PaymentTermId");
        Ref<WorkOrder, WorkOrder>("WarrantyOf");
        foreach (var field in new[] { "AttendantId", "TechnicianId" })
            work.HasOne<CompanyUser>().WithMany().HasForeignKey(field, "TenantId", "CompanyId").OnDelete(DeleteBehavior.Restrict);
        work.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique();
        work.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Status, x.TechnicianId });
        work.Property(x => x.Total).HasPrecision(18, 2);
        foreach (var field in new[] { "Details", "Lines", "History", "Payments" }) work.Property(field).HasColumnType("jsonb");
        work.ToTable(b => b.HasCheckConstraint("ck_work_total", "total >= 0 AND revision >= 1"));
        var visit = Row<AssetVisit>("asset_visit");
        Ref<AssetVisit, WorkOrder>("WorkOrderId");
        Ref<AssetVisit, ServiceAsset>("AssetId");
        visit.HasIndex(x => new { x.TenantId, x.CompanyId, x.AssetId, x.WorkOrderId }).IsUnique();
        Row<WorkEvidence>("evidence");
        Ref<WorkEvidence, WorkOrder>("WorkOrderId");
        Ref<Sale, WorkOrder>("ServiceOrderId");
        Ref<FinanceTitle, WorkOrder>("ServiceOrderId");
        model.Entity<Sale>().HasIndex(x => new { x.TenantId, x.CompanyId, x.ServiceOrderId }).IsUnique();
        model.Entity<FinanceTitle>().HasIndex(x => new { x.TenantId, x.CompanyId, x.ServiceOrderId }).IsUnique();
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "service"))
            foreach (var p in entity.GetProperties())
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
