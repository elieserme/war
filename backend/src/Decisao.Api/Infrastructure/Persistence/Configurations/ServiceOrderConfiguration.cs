// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderConfiguration : IEntityTypeConfiguration<ServiceOrder>
{
    public void Configure(EntityTypeBuilder<ServiceOrder> builder)
    {
        builder.ToTable("service_order", t =>
        {
            t.HasCheckConstraint("ck_service_order_status", "status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')");
            t.HasCheckConstraint("ck_service_order_priority", "priority in ('low', 'normal', 'high', 'urgent')");
            t.HasCheckConstraint("ck_service_order_service_location", "service_location in ('in_store', 'on_site', 'remote')");
            t.HasCheckConstraint("ck_service_order_approval_status", "approval_status in ('pending', 'approved', 'rejected')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(30);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.Priority).HasMaxLength(10);
        builder.Property(e => e.ContactName).HasMaxLength(255);
        builder.Property(e => e.ContactPhone).HasMaxLength(20);
        builder.Property(e => e.ServiceLocation).HasMaxLength(10);
        builder.Property(e => e.ServiceAddress).HasColumnType("jsonb");
        builder.Property(e => e.CancelReason).HasMaxLength(1000);
        builder.Property(e => e.ReportedIssue).HasMaxLength(5000);
        builder.Property(e => e.Diagnosis).HasMaxLength(5000);
        builder.Property(e => e.Solution).HasMaxLength(5000);
        builder.Property(e => e.InternalNotes).HasMaxLength(5000);
        builder.Property(e => e.CustomerNotes).HasMaxLength(5000);
        builder.Property(e => e.ApprovalStatus).HasMaxLength(10);
        builder.Property(e => e.ApprovedByName).HasMaxLength(255);
        builder.Property(e => e.ApprovalChannel).HasMaxLength(20);
        builder.Property(e => e.SubtotalProducts).HasPrecision(15, 2);
        builder.Property(e => e.SubtotalServices).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.OtherAmount).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.PaidAmount).HasPrecision(15, 2);
        builder.Property(e => e.CustomerSignaturePath).HasMaxLength(255);
        builder.Property(e => e.TechnicianSignaturePath).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.UpdatedAt, e.Id }).HasDatabaseName("ix_service_order_sync");
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_service_order_number");
        builder.HasIndex(e => new { e.TenantId, e.Status }).HasDatabaseName("ix_service_order_status");
        builder.HasIndex(e => new { e.TenantId, e.TechnicianId, e.Status }).HasDatabaseName("ix_service_order_technician_id_status");
        builder.HasIndex(e => new { e.TenantId, e.CustomerId }).HasDatabaseName("ix_service_order_customer_id");
        builder.HasIndex(e => new { e.TenantId, e.AttendantId }).HasDatabaseName("ix_service_order_attendant_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_tenant_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.CustomerId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_customer_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_store_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_warehouse_id");
        builder.HasOne<SalesOrder>().WithMany().HasForeignKey(e => new { e.TenantId, e.SalesOrderId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_sales_order_id");
        builder.HasOne<PaymentTerm>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentTermId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_payment_term_id");
    }
}
