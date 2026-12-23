using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Company(ModelBuilder model)
    {
        var table = model.Entity("company");
        table.ToTable("company");
        table.Property<string>("id").HasColumnType("character varying(14)").IsRequired().ValueGeneratedNever();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<string>("legal_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("trade_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("tax_regime").HasColumnType("character varying(30)").IsRequired();
        table.Property<string?>("state_registration").HasColumnType("character varying(255)");
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<string?>("phone").HasColumnType("character varying(30)");
        table.Property<string?>("zip_code").HasColumnType("character varying(8)");
        table.Property<string?>("street").HasColumnType("character varying(255)");
        table.Property<string?>("number").HasColumnType("character varying(255)");
        table.Property<string?>("complement").HasColumnType("character varying(255)");
        table.Property<string?>("district").HasColumnType("character varying(255)");
        table.Property<string?>("city").HasColumnType("character varying(255)");
        table.Property<string?>("city_ibge_code").HasColumnType("character varying(7)");
        table.Property<string?>("state").HasColumnType("character varying(2)");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'active'");
        table.Property<string?>("terms_version").HasColumnType("character varying(20)");
        table.Property<string?>("logo_path").HasColumnType("character varying(500)");
        table.Property<DateTimeOffset?>("last_access_at").HasColumnType("timestamp with time zone");
        table.Property<short>("inactivity_warnings").HasColumnType("smallint").IsRequired().HasDefaultValueSql("0");
        table.Property<DateTimeOffset?>("inactivity_warned_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_company");
        table.ToTable(t => t.HasCheckConstraint("ck_company_status", "(status in ('active', 'suspended', 'cancelled'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_company_tax_regime", "(tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real'))"));
        table.Property<DateTimeOffset?>("blocked_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("blocked_reason").HasColumnType("character varying(500)");
        table.Property<string?>("cnae").HasColumnType("character varying(7)");
        table.Property<string?>("municipal_registration").HasColumnType("character varying(50)");
        table.Property<string>("settings").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string?>("website").HasColumnType("character varying(255)");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().HasDefaultValueSql("uuidv7()");
        table.Property<string?>("sync_generation");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasAlternateKey("company_uuid").HasName("AK_company_tenant_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasAlternateKey("tenant_id", "company_uuid").HasName("ak_company_scope");
        table.HasOne("tenant", null).WithMany().HasForeignKey("tenant_id")
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_company_tenant");
        table.HasIndex(new[] { "last_access_at" }, "ix_company_last_access_at");
    }
}
