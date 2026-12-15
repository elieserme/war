using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

internal static class FiscalColumns
{
    public const string Environments = "(environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])";
    public const string Live = "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text])";
    public const string Followed = "(status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text])";

    public static void Certificate<T>(EntityTypeBuilder<T> builder) where T : class, ICertificateHolder
    {
        builder.Property(e => e.CertificateSubject).HasMaxLength(500);
        builder.Property(e => e.CertificateCnpj).HasMaxLength(14);
        builder.Property(e => e.CertificateIssuer).HasMaxLength(500);
        builder.Property(e => e.CertificateSerial).HasMaxLength(100);
        builder.Property(e => e.CertificateThumbprint).HasMaxLength(100);
    }

    public static void Nfse<T>(EntityTypeBuilder<T> builder) where T : class, INfseSettings
    {
        builder.Property(e => e.NfseEnabled).HasDefaultValue(false);
        builder.Property(e => e.NfseEnvironment).HasMaxLength(20).HasDefaultValue("homologacao");
        builder.Property(e => e.NfseProvider).HasMaxLength(100);
        builder.Property(e => e.NfseCityEnvironments).HasColumnType("character varying(20)[]").HasDefaultValueSql("'{}'");
        builder.Property(e => e.NfseCityCredentials).HasColumnType("character varying(30)[]").HasDefaultValueSql("'{}'");
        builder.Property(e => e.NfseNationalCode).HasMaxLength(6);
        builder.Property(e => e.NfseMunicipalCode).HasMaxLength(20);
        builder.Property(e => e.NfseIssRate).HasPrecision(5, 2);
        builder.Property(e => e.NfseSpecialRegime).HasDefaultValue((short)0);
    }

    public static void Note<T>(EntityTypeBuilder<T> builder) where T : FiscalNote
    {
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(5);
        builder.Property(e => e.Environment).HasMaxLength(20);
        builder.Property(e => e.Status).HasMaxLength(12).HasDefaultValue("pending");
        builder.Property(e => e.AcbrId).HasMaxLength(100);
        builder.Property(e => e.Series).HasMaxLength(5);
        builder.Property(e => e.Number).HasMaxLength(20);
        builder.Property(e => e.AccessKey).HasMaxLength(60);
        builder.Property(e => e.VerificationCode).HasMaxLength(60);
        builder.Property(e => e.LinkUrl).HasMaxLength(1000);
        builder.Property(e => e.CustomerName).HasMaxLength(300);
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.Request).HasColumnType("jsonb");
        builder.Property(e => e.Messages).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.XmlPath).HasMaxLength(255);
        builder.Property(e => e.PdfPath).HasMaxLength(255);
        builder.Property(e => e.CancelReason).HasMaxLength(255);
        builder.Ignore(e => e.Created);
        builder.Ignore(e => e.Company);
        builder.Ignore(e => e.Platform);
        builder.Ignore(e => e.Source);
        builder.Ignore(e => e.SourceRef);
        builder.Ignore(e => e.SourceLabel);
    }
}

public sealed class AcbrTokenConfiguration : IEntityTypeConfiguration<AcbrToken>
{
    public void Configure(EntityTypeBuilder<AcbrToken> builder)
    {
        builder.ToTable("acbr_token", t => t.HasCheckConstraint("ck_acbr_token_single", "id = 1"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever().HasDefaultValue((short)1);
    }
}

public sealed class FiscalSettingsConfiguration : IEntityTypeConfiguration<FiscalSettings>
{
    public void Configure(EntityTypeBuilder<FiscalSettings> builder)
    {
        builder.ToTable("fiscal_settings", t =>
        {
            t.HasCheckConstraint("ck_fiscal_settings_nfe_environment", "(nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
            t.HasCheckConstraint("ck_fiscal_settings_nfse_environment", "(nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
            t.HasCheckConstraint("ck_fiscal_settings_nfce_environment", "(nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
        });
        builder.HasKey(e => e.TenantId);
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.NfeEnabled).HasDefaultValue(false);
        builder.Property(e => e.NfeEnvironment).HasMaxLength(20).HasDefaultValue("homologacao");
        builder.Property(e => e.NfeSeries).HasDefaultValue((short)1);
        builder.Property(e => e.NfeNextNumberHomologacao).HasDefaultValue(1);
        builder.Property(e => e.NfeNextNumberProducao).HasDefaultValue(1);
        builder.Property(e => e.NfeOperationNature).HasMaxLength(60).HasDefaultValue("Venda de mercadoria");
        builder.Property(e => e.NfeCfopInternal).HasMaxLength(4).HasDefaultValue("5102");
        builder.Property(e => e.NfeCfopInterstate).HasMaxLength(4).HasDefaultValue("6102");
        builder.Property(e => e.NfeAdditionalInfo).HasMaxLength(2000);
        builder.Property(e => e.NfceEnabled).HasDefaultValue(false);
        builder.Property(e => e.NfceEnvironment).HasMaxLength(20).HasDefaultValue("homologacao");
        builder.Property(e => e.NfceSeries).HasDefaultValue((short)1);
        builder.Property(e => e.NfceNextNumberHomologacao).HasDefaultValue(1);
        builder.Property(e => e.NfceNextNumberProducao).HasDefaultValue(1);
        FiscalColumns.Nfse(builder);
        FiscalColumns.Certificate(builder);
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_fiscal_settings_tenant_id");
    }
}

public sealed class FiscalDocumentConfiguration : IEntityTypeConfiguration<FiscalDocument>
{
    public void Configure(EntityTypeBuilder<FiscalDocument> builder)
    {
        builder.ToTable("fiscal_document", t =>
        {
            t.HasCheckConstraint("ck_fiscal_document_environment", FiscalColumns.Environments);
            t.HasCheckConstraint("ck_fiscal_document_kind", "(kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text])");
            t.HasCheckConstraint("ck_fiscal_document_source_type", "(source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text])");
            t.HasCheckConstraint("ck_fiscal_document_status",
                "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text])");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        FiscalColumns.Note(builder);
        builder.Property(e => e.SourceType).HasMaxLength(20);
        builder.Property(e => e.SourceCode).HasMaxLength(30);
        builder.Property(e => e.QrCode).HasMaxLength(1000);
        builder.Property(e => e.ConsultUrl).HasMaxLength(255);
        builder.Property(e => e.Contingency).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.TenantId, e.CreatedAt }).HasDatabaseName("ix_fiscal_document_created_at");
        builder.HasIndex(e => e.NextCheckAt).HasDatabaseName("ix_fiscal_document_next_check_at").HasFilter(FiscalColumns.Followed);
        builder.HasIndex(e => new { e.TenantId, e.SourceType, e.SourceId, e.Kind }).IsUnique().HasDatabaseName("uq_fiscal_document_source")
            .HasFilter(FiscalColumns.Live);
        // A number of an NF-e (or NFC-e) is used once; a rejected one (or one the ACBr API refused) is issued again
        builder.HasIndex(e => new { e.TenantId, e.Kind, e.Environment, e.Series, e.Number }).IsUnique().HasDatabaseName("uq_fiscal_document_number")
            .HasFilter("((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_fiscal_document_tenant_id");
    }
}

public sealed class FiscalEventConfiguration : IEntityTypeConfiguration<FiscalEvent>
{
    public void Configure(EntityTypeBuilder<FiscalEvent> builder)
    {
        builder.ToTable("fiscal_event", t =>
        {
            t.HasCheckConstraint("ck_fiscal_event_correction",
                "((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20))");
            t.HasCheckConstraint("ck_fiscal_event_environment", FiscalColumns.Environments);
            t.HasCheckConstraint("ck_fiscal_event_inutilization",
                "((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start))");
            t.HasCheckConstraint("ck_fiscal_event_model", "model = ANY (ARRAY[55, 65])");
            t.HasCheckConstraint("ck_fiscal_event_kind", "(kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text])");
            t.HasCheckConstraint("ck_fiscal_event_status", "(status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text])");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(15);
        builder.Property(e => e.Model).HasDefaultValue((short)55);
        builder.Property(e => e.Environment).HasMaxLength(20);
        builder.Property(e => e.Text).HasMaxLength(1000);
        builder.Property(e => e.Status).HasMaxLength(12).HasDefaultValue("pending");
        builder.Property(e => e.AcbrId).HasMaxLength(100);
        builder.Property(e => e.Protocol).HasMaxLength(60);
        builder.Property(e => e.Messages).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.XmlPath).HasMaxLength(255);
        builder.Property(e => e.PdfPath).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.DocumentId, e.CreatedAt }).HasDatabaseName("ix_fiscal_event_document_id");
        builder.HasIndex(e => new { e.TenantId, e.Kind, e.CreatedAt }).HasDatabaseName("ix_fiscal_event_kind");
        builder.HasIndex(e => new { e.TenantId, e.CreatedAt }).HasDatabaseName("ix_fiscal_event_created_at");
        builder.HasIndex(e => e.NextCheckAt).HasDatabaseName("ix_fiscal_event_next_check_at").HasFilter("(status)::text = 'pending'::text");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_fiscal_event_tenant_id");
        builder.HasOne<FiscalDocument>().WithMany().HasForeignKey(e => new { e.TenantId, e.DocumentId }).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_fiscal_event_document_id");
    }
}

/// <summary>The PDVs of the contingência off-line of the NFC-e (docs/11 §14.6)</summary>
public sealed class NfceStationConfiguration : IEntityTypeConfiguration<NfceStation>
{
    public void Configure(EntityTypeBuilder<NfceStation> builder)
    {
        builder.ToTable("nfce_station", t => t.HasCheckConstraint("ck_nfce_station_series", "(series >= 1) AND (series <= 889)"));
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(100);
        builder.HasIndex(e => new { e.TenantId, e.Series }).IsUnique().HasDatabaseName("uq_nfce_station_series");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_nfce_station_tenant_id");
    }
}

public sealed class PlatformFiscalSettingsConfiguration : IEntityTypeConfiguration<PlatformFiscalSettings>
{
    public void Configure(EntityTypeBuilder<PlatformFiscalSettings> builder)
    {
        builder.ToTable("platform_fiscal_settings", t =>
        {
            t.HasCheckConstraint("ck_platform_fiscal_settings_nfse_environment",
                "(nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
            t.HasCheckConstraint("ck_platform_fiscal_settings_one", "id = 1");
            t.HasCheckConstraint("ck_platform_fiscal_settings_tax_regime",
                "(tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text])");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever().HasDefaultValue((short)1);
        builder.Property(e => e.Cnpj).HasMaxLength(14);
        builder.Property(e => e.LegalName).HasMaxLength(255);
        builder.Property(e => e.TradeName).HasMaxLength(255);
        builder.Property(e => e.MunicipalRegistration).HasMaxLength(50);
        builder.Property(e => e.TaxRegime).HasMaxLength(30).HasDefaultValue("simples_nacional");
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(30);
        builder.Property(e => e.ZipCode).HasMaxLength(8);
        builder.Property(e => e.Street).HasMaxLength(255);
        builder.Property(e => e.Number).HasMaxLength(255);
        builder.Property(e => e.Complement).HasMaxLength(255);
        builder.Property(e => e.District).HasMaxLength(255);
        builder.Property(e => e.City).HasMaxLength(255);
        builder.Property(e => e.CityIbgeCode).HasMaxLength(7);
        builder.Property(e => e.State).HasMaxLength(2);
        builder.Property(e => e.NfseDescription).HasMaxLength(500);
        FiscalColumns.Nfse(builder);
        FiscalColumns.Certificate(builder);
    }
}

public sealed class PlatformFiscalDocumentConfiguration : IEntityTypeConfiguration<PlatformFiscalDocument>
{
    public void Configure(EntityTypeBuilder<PlatformFiscalDocument> builder)
    {
        builder.ToTable("platform_fiscal_document", t =>
        {
            t.HasCheckConstraint("ck_platform_fiscal_document_environment", FiscalColumns.Environments);
            t.HasCheckConstraint("ck_platform_fiscal_document_kind", "(kind)::text = 'nfse'::text");
            t.HasCheckConstraint("ck_platform_fiscal_document_status",
                "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text])");
        });
        builder.HasKey(e => e.Id);
        FiscalColumns.Note(builder);
        builder.Property(e => e.Kind).HasDefaultValue("nfse");
        builder.Ignore(e => e.QrCode);
        builder.Ignore(e => e.ConsultUrl);
        builder.Ignore(e => e.Contingency);
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.HasIndex(e => new { e.CompanyId, e.CreatedAt }).HasDatabaseName("ix_platform_fiscal_document_company_id");
        builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_platform_fiscal_document_created_at");
        builder.HasIndex(e => new { e.InvoiceId, e.CreatedAt }).HasDatabaseName("ix_platform_fiscal_document_invoice_id");
        builder.HasIndex(e => e.NextCheckAt).HasDatabaseName("ix_platform_fiscal_document_next_check_at").HasFilter(FiscalColumns.Followed);
        builder.HasIndex(e => e.InvoiceId).IsUnique().HasDatabaseName("uq_platform_fiscal_document_invoice").HasFilter(FiscalColumns.Live);
        builder.HasOne<Invoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_platform_fiscal_document_invoice_id");
    }
}
