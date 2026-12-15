// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.ToTable("company", t =>
        {
            t.HasCheckConstraint("ck_company_tax_regime", "tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real')");
            t.HasCheckConstraint("ck_company_status", "status in ('active', 'suspended', 'cancelled')");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasMaxLength(14);
        builder.Property(e => e.LegalName).HasMaxLength(255);
        builder.Property(e => e.TradeName).HasMaxLength(255);
        builder.Property(e => e.TaxRegime).HasMaxLength(30);
        builder.Property(e => e.StateRegistration).HasMaxLength(255);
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
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.TermsVersion).HasMaxLength(20);
        builder.Property(e => e.LogoPath).HasMaxLength(500);
        builder.Property(e => e.MunicipalRegistration).HasMaxLength(50);
        builder.Property(e => e.Cnae).HasMaxLength(7);
        builder.Property(e => e.Website).HasMaxLength(255);
        builder.Property(e => e.Settings).HasColumnType("jsonb").HasDefaultValueSql("'{}'");
        builder.Property(e => e.BlockedReason).HasMaxLength(500);
        builder.HasIndex(e => e.LastAccessAt).HasDatabaseName("ix_company_last_access_at");
    }
}
