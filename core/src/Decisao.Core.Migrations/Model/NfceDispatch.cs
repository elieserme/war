using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    // SP65 homologation only. A locally validated document has no dispatch yet.
    private static void NfceDispatch(ModelBuilder model)
    {
        var table = model.Entity("nfce_dispatch");
        table.ToTable("nfce_dispatch");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("store_id").IsRequired();
        table.Property<Guid>("document_id").ValueGeneratedNever();
        table.Property<Guid>("sale_id").IsRequired();
        table.Property<string>("access_key").HasMaxLength(44).IsRequired();
        table.Property<string?>("digest").HasMaxLength(64);
        table.Property<string?>("sync_generation");
        table.Property<DateTimeOffset?>("next_attempt");
        table.Property<DateTimeOffset?>("checked_at");
        table.Property<string?>("service_code").HasMaxLength(40);
        table.Property<string?>("protocol").HasMaxLength(17);
        table.Property<string?>("cancel_protocol").HasMaxLength(17);
        table.Property<string>("status").HasMaxLength(16).IsRequired();
        table.Property<string?>("code").HasMaxLength(40);
        table.Property<int>("attempts").IsRequired();
        table.Property<string?>("cancel_status").HasMaxLength(16);
        table.Property<string?>("cancel_code").HasMaxLength(40);
        table.Property<int>("cancel_attempts").IsRequired();
        table.Property<bool>("rechecked").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "document_id").HasName("pk_nfce_dispatch");
        table.HasOne("fiscal_issuer", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "store_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_nfce_dispatch_issuer");
        table.HasOne("sales_order", null).WithMany().HasForeignKey("company_uuid", "sale_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_nfce_dispatch_sale");
        table.HasIndex("tenant_id", "company_uuid", "access_key").IsUnique().HasDatabaseName("uq_nfce_dispatch_key");
        table.HasIndex("tenant_id", "company_uuid", "store_id", "document_id").HasDatabaseName("ix_nfce_dispatch_store");
        table.ToTable(t => t.HasCheckConstraint("ck_nfce_dispatch", """
            access_key ~ '^[0-9]{44}$' and attempts >= 0 and cancel_attempts >= 0
            and status in ('pending','lookup','review','rejected','authorized')
            and (cancel_status is null or (status = 'authorized'
                and cancel_status in ('pending','lookup','review','rejected','cancelled')))
            """));
    }
}
