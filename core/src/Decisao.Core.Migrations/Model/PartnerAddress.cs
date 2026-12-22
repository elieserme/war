using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PartnerAddress(ModelBuilder model)
    {
        var table = model.Entity("partner_address");
        table.ToTable("partner_address");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("partner_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("zip_code").HasColumnType("character varying(8)");
        table.Property<string>("street").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("number").HasColumnType("character varying(20)");
        table.Property<string?>("complement").HasColumnType("character varying(255)");
        table.Property<string?>("district").HasColumnType("character varying(255)");
        table.Property<string>("city").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("city_ibge_code").HasColumnType("character varying(7)");
        table.Property<string>("state").HasColumnType("character varying(2)").IsRequired();
        table.Property<string>("country").HasColumnType("character varying(2)").IsRequired();
        table.Property<bool>("is_default").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_partner_address");
        table.ToTable(t => t.HasCheckConstraint("ck_partner_address_kind", "(kind in ('main', 'billing', 'shipping', 'other'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "partner_id" }, "ix_partner_address_partner_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_partner_address_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_partner_address_tenant_company");
    }
}
