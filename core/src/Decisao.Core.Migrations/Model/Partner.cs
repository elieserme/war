using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Partner(ModelBuilder model)
    {
        var table = model.Entity("partner");
        table.ToTable("partner");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string?>("code").HasColumnType("character varying(50)");
        table.Property<string>("person_type").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("document").HasColumnType("character varying(14)");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("trade_name").HasColumnType("character varying(255)");
        table.Property<string?>("state_registration").HasColumnType("character varying(30)");
        table.Property<string>("ie_indicator").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("municipal_registration").HasColumnType("character varying(30)");
        table.Property<DateOnly?>("birth_date").HasColumnType("date");
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<string?>("phone").HasColumnType("character varying(20)");
        table.Property<string?>("mobile").HasColumnType("character varying(20)");
        table.Property<string?>("whatsapp").HasColumnType("character varying(20)");
        table.Property<bool>("is_customer").HasColumnType("boolean").IsRequired();
        table.Property<bool>("is_supplier").HasColumnType("boolean").IsRequired();
        table.Property<decimal>("credit_limit").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<Guid?>("default_payment_term_id").HasColumnType("uuid");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<string[]>("tags").HasColumnType("text[]").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_partner");
        table.ToTable(t => t.HasCheckConstraint("ck_partner_customer_or_supplier", "(is_customer or is_supplier)"));
        table.ToTable(t => t.HasCheckConstraint("ck_partner_ie_indicator", "(ie_indicator in ('contributor', 'exempt', 'non_contributor'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_partner_person_type", "(person_type in ('individual', 'company'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "name" }, "ix_partner_name");
        table.HasIndex(new[] { "company_uuid", "default_payment_term_id" }, "ix_partner_tenant_id_default_payment_term_id");
        table.HasIndex(new[] { "company_uuid", "document" }, "uq_partner_document").IsUnique().HasFilter("deleted_at IS NULL");
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_partner_sync");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_partner_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_partner_tenant_company");
    }
}
