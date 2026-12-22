using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Membership(ModelBuilder model)
    {
        var table = model.Entity("membership");
        table.ToTable("membership");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<bool>("is_owner").HasColumnType("boolean").IsRequired();
        table.Property<string?>("job_title").HasColumnType("character varying(255)");
        table.Property<decimal>("commission_percent").HasColumnType("numeric(7,4)").IsRequired().HasDefaultValueSql("0");
        table.Property<Guid?>("default_store_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("joined_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_membership");
        table.ToTable(t => t.HasCheckConstraint("ck_membership_status", "(status in ('active', 'suspended'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "default_store_id" }, "ix_membership_tenant_id_default_store_id");
        table.HasIndex(new[] { "company_uuid", "user_id" }, "uq_membership_user_id").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_membership_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_membership_tenant_company");
    }
}
