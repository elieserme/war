using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalSettings(ModelBuilder model)
    {
        var table = model.Entity("fiscal_settings");
        table.ToTable("fiscal_settings");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<bool>("nfe_enabled").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<string>("nfe_environment").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'homologacao'");
        table.Property<short>("nfe_series").HasColumnType("smallint").IsRequired().HasDefaultValueSql("1");
        table.Property<int>("nfe_next_number_homologacao").HasColumnType("integer").IsRequired().HasDefaultValueSql("1");
        table.Property<int>("nfe_next_number_producao").HasColumnType("integer").IsRequired().HasDefaultValueSql("1");
        table.Property<string>("nfe_operation_nature").HasColumnType("character varying(60)").IsRequired().HasDefaultValueSql("'Venda de mercadoria'");
        table.Property<string>("nfe_cfop_internal").HasColumnType("character varying(4)").IsRequired().HasDefaultValueSql("'5102'");
        table.Property<string>("nfe_cfop_interstate").HasColumnType("character varying(4)").IsRequired().HasDefaultValueSql("'6102'");
        table.Property<string?>("nfe_additional_info").HasColumnType("character varying(2000)");
        table.Property<bool>("nfse_enabled").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<string>("nfse_environment").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'homologacao'");
        table.Property<string?>("nfse_provider").HasColumnType("character varying(100)");
        table.Property<string[]>("nfse_city_environments").HasColumnType("character varying(20)[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string[]>("nfse_city_credentials").HasColumnType("character varying(30)[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string?>("nfse_national_code").HasColumnType("character varying(6)");
        table.Property<string?>("nfse_municipal_code").HasColumnType("character varying(20)");
        table.Property<decimal?>("nfse_iss_rate").HasColumnType("numeric(5,2)");
        table.Property<short>("nfse_special_regime").HasColumnType("smallint").IsRequired().HasDefaultValueSql("0");
        table.Property<string?>("nfse_prefecture_sealed").HasColumnType("text");
        table.Property<string?>("certificate_subject").HasColumnType("character varying(500)");
        table.Property<string?>("certificate_cnpj").HasColumnType("character varying(14)");
        table.Property<string?>("certificate_issuer").HasColumnType("character varying(500)");
        table.Property<string?>("certificate_serial").HasColumnType("character varying(100)");
        table.Property<string?>("certificate_thumbprint").HasColumnType("character varying(100)");
        table.Property<DateTimeOffset?>("certificate_valid_from").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("certificate_valid_until").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("certificate_uploaded_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("certificate_uploaded_by").HasColumnType("uuid");
        table.Property<short?>("certificate_warned_days").HasColumnType("smallint");
        table.Property<DateTimeOffset?>("acbr_synced_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid").HasName("pk_fiscal_settings");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_settings_nfe_environment", "((nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_settings_nfse_environment", "((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.Property<int?>("nfce_csc_id").HasColumnType("integer");
        table.Property<string?>("nfce_csc_sealed").HasColumnType("text");
        table.Property<bool>("nfce_enabled").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<string>("nfce_environment").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'homologacao'");
        table.Property<int>("nfce_next_number_homologacao").HasColumnType("integer").IsRequired().HasDefaultValueSql("1");
        table.Property<int>("nfce_next_number_producao").HasColumnType("integer").IsRequired().HasDefaultValueSql("1");
        table.Property<short>("nfce_series").HasColumnType("smallint").IsRequired().HasDefaultValueSql("1");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_settings_nfce_environment", "((nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_fiscal_settings_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_fiscal_settings_tenant_company");
    }
}
