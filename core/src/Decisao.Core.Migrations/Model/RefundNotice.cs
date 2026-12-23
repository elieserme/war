using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void RefundNotice(ModelBuilder model)
    {
        var table = model.Entity("refund_notice");
        table.ToTable("refund_notice");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("invoice_id").IsRequired();
        table.Property<string>("payment_id").HasMaxLength(50).IsRequired();
        table.Property<decimal>("cumulative_amount").HasPrecision(12, 2).IsRequired();
        table.Property<DateTimeOffset>("received_at").IsRequired();
        table.Property<DateTimeOffset?>("dismissed_at");
        table.Property<Guid?>("administrator_id");
        table.Property<string?>("reason").HasMaxLength(500);
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_refund_notice");
        table.HasIndex("tenant_id", "company_uuid", "invoice_id", "payment_id", "cumulative_amount")
            .IsUnique().HasDatabaseName("uq_refund_notice_amount");
        table.HasOne("invoice", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "invoice_id")
            .HasPrincipalKey("tenant_id", "company_uuid", "id").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_refund_notice_invoice");
        table.HasOne("platform_account", null).WithMany().HasForeignKey("administrator_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_refund_notice_operator");
        table.ToTable(t => t.HasCheckConstraint("ck_refund_notice_decision", """
            cumulative_amount > 0 and (
              (dismissed_at is null and administrator_id is null and reason is null)
              or (dismissed_at is not null and administrator_id is not null and reason is not null and length(trim(reason)) > 0))
            """));
    }
}
