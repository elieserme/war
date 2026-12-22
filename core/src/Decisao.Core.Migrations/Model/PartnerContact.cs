using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PartnerContact(ModelBuilder model)
    {
        var table = model.Entity("partner_contact");
        table.ToTable("partner_contact");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("partner_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("role").HasColumnType("character varying(255)");
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<string?>("phone").HasColumnType("character varying(20)");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_partner_contact");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "partner_id" }, "ix_partner_contact_partner_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_partner_contact_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_partner_contact_tenant_company");
    }
}
