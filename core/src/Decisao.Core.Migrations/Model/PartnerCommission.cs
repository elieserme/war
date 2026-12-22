using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PartnerCommission(ModelBuilder model)
    {
        var table = model.Entity("partner_commission");
        table.ToTable("partner_commission");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("partner_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<string>("company_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<Guid>("invoice_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("base").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal>("percent").HasColumnType("numeric(5,2)").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<Guid?>("payout_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_partner_commission");
        table.ToTable(t => t.HasCheckConstraint("ck_partner_commission_amount", "(amount <> 0)"));
        table.HasIndex(new[] { "invoice_id" }, "ix_partner_commission_invoice_id");
        table.HasIndex(new[] { "partner_id", "payout_id" }, "ix_partner_commission_partner_id");
        table.HasIndex(new[] { "payout_id" }, "ix_partner_commission_payout_id");
        table.HasIndex(new[] { "invoice_id" }, "uq_partner_commission_invoice").IsUnique().HasFilter("amount > 0");
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_partner_commission_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_partner_commission_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_partner_commission_tenant_company");
    }
}
