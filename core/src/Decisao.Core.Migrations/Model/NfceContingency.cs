using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void NfceContingency(ModelBuilder model)
    {
        var table = model.Entity("nfce_contingency");
        table.ToTable("nfce_contingency");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("store_id").IsRequired();
        table.Property<Guid>("sale_id").IsRequired();
        table.Property<Guid>("series_id").IsRequired();
        // Central requests share document, sale and numbering uniqueness with signed contingencies.
        table.Property<Guid?>("terminal_id");
        table.Property<string?>("sync_generation");
        table.Property<Guid>("created_by").IsRequired();
        table.Property<DateTimeOffset>("created_at").IsRequired();
        table.Property<DateTimeOffset>("issued_at").IsRequired();
        table.Property<int>("number").IsRequired();
        table.Property<string?>("digest").HasMaxLength(64);
        table.Property<string>("request_hash").HasMaxLength(64).IsRequired();
        table.Property<byte[]>("body").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_nfce_contingency");
        table.HasOne("fiscal_series", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "series_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_nfce_contingency_series");
        table.HasOne("sales_order", null).WithMany().HasForeignKey("company_uuid", "sale_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_nfce_contingency_sale");
        table.HasIndex("tenant_id", "company_uuid", "sale_id").IsUnique().HasDatabaseName("uq_nfce_contingency_sale");
        table.HasIndex("tenant_id", "company_uuid", "series_id", "number").IsUnique().HasDatabaseName("uq_nfce_contingency_number");
        table.HasIndex("tenant_id", "company_uuid", "store_id", "created_at").HasDatabaseName("ix_nfce_contingency_store");
        table.ToTable(t => t.HasCheckConstraint("ck_nfce_contingency", """
            number between 1 and 999999999 and ((terminal_id is null and digest is null)
                or (terminal_id is not null and digest is not null and digest ~ '^[0-9A-F]{64}$'))
            and request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28
            """));
    }
}
