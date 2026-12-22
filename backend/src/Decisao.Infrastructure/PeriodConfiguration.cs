using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed record PeriodChange(Guid TenantId, Guid CompanyId, Guid Id, DateOnly Month, int Revision,
    bool Closed, string Reason, Guid ActorId, DateTime RecordedAt) : ICompanyRow;

internal sealed class PeriodConfiguration : IEntityTypeConfiguration<PeriodChange>
{
    /// <summary>Maps period closure records and their accounting scope.</summary>
    public void Configure(EntityTypeBuilder<PeriodChange> b)
    {
        b.ToTable("period", "ledger", t => t.HasCheckConstraint("ck_period",
            "extract(day from month) = 1 AND revision > 0 AND length(trim(reason)) > 0"));
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Month, x.Revision }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.TenantId).HasColumnName("tenant_id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Month).HasColumnName("month");
        b.Property(x => x.Revision).HasColumnName("revision");
        b.Property(x => x.Closed).HasColumnName("closed");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500);
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.RecordedAt).HasColumnName("recorded_at");
    }
}
