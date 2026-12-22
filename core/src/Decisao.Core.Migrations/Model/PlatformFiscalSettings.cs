using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformFiscalSettings(ModelBuilder model)
    {
        var table = model.Entity("platform_fiscal_settings");
        table.ToTable("platform_fiscal_settings");
        table.Property<short>("id").HasColumnType("smallint").IsRequired().HasDefaultValueSql("1");
        table.Property<string?>("cnpj").HasColumnType("character varying(14)");
        table.Property<string?>("legal_name").HasColumnType("character varying(255)");
        table.Property<string?>("trade_name").HasColumnType("character varying(255)");
        table.Property<string?>("municipal_registration").HasColumnType("character varying(50)");
        table.Property<string>("tax_regime").HasColumnType("character varying(30)").IsRequired().HasDefaultValueSql("'simples_nacional'");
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
        table.Property<bool>("nfse_enabled").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<string>("nfse_environment").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'homologacao'");
        table.Property<string?>("nfse_provider").HasColumnType("character varying(100)");
        table.Property<string[]>("nfse_city_environments").HasColumnType("character varying(20)[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string[]>("nfse_city_credentials").HasColumnType("character varying(30)[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<string?>("nfse_national_code").HasColumnType("character varying(6)");
        table.Property<string?>("nfse_municipal_code").HasColumnType("character varying(20)");
        table.Property<decimal?>("nfse_iss_rate").HasColumnType("numeric(5,2)");
        table.Property<short>("nfse_special_regime").HasColumnType("smallint").IsRequired().HasDefaultValueSql("0");
        table.Property<string?>("nfse_description").HasColumnType("character varying(500)");
        table.Property<string?>("certificate_subject").HasColumnType("character varying(500)");
        table.Property<string?>("certificate_cnpj").HasColumnType("character varying(14)");
        table.Property<string?>("certificate_issuer").HasColumnType("character varying(500)");
        table.Property<string?>("certificate_serial").HasColumnType("character varying(100)");
        table.Property<string?>("certificate_thumbprint").HasColumnType("character varying(100)");
        table.Property<DateTimeOffset?>("certificate_valid_from").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("certificate_valid_until").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("certificate_uploaded_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("certificate_uploaded_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("acbr_synced_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("id").HasName("pk_platform_fiscal_settings");
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_settings_nfse_environment", "((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_settings_one", "(id = 1)"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_settings_tax_regime", "((tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text]))"));
    }
}
