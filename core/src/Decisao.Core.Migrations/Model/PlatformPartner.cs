using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformPartner(ModelBuilder model)
    {
        var table = model.Entity("platform_partner");
        table.ToTable("platform_partner");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'other'");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("document").HasColumnType("character varying(14)");
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<string?>("phone").HasColumnType("character varying(20)");
        table.Property<string>("referral_code").HasColumnType("character varying(30)").IsRequired();
        table.Property<decimal>("commission_percent").HasColumnType("numeric(5,2)").IsRequired().HasDefaultValueSql("0.0");
        table.Property<int?>("commission_months").HasColumnType("integer");
        table.Property<string?>("pix_key").HasColumnType("character varying(255)");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'active'");
        table.Property<string?>("notes").HasColumnType("character varying(2000)");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_platform_partner");
        table.ToTable(t => t.HasCheckConstraint("ck_platform_partner_commission_months", "(commission_months is null or commission_months > 0)"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_partner_commission_percent", "(commission_percent >= 0 and commission_percent <= 100)"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_partner_kind", "(kind in ('consultant', 'accountant', 'other'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_partner_status", "(status in ('active', 'inactive'))"));
        table.HasIndex(new[] { "referral_code" }, "uq_platform_partner_referral_code").IsUnique();
    }
}
