using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed record ReportShare(Guid TenantId, Guid CompanyId, Guid OwnerId, Guid ReportId, int Revision,
    Guid Id, bool TenantWide, DateTime PublishedAt) : ICompanyRow
{
    public DateTime? RevokedAt { get; set; }
}

internal sealed class ReportShareConfiguration : IEntityTypeConfiguration<ReportShare>
{
    /// <summary>Maps report publications and their audience restrictions.</summary>
    public void Configure(EntityTypeBuilder<ReportShare> b)
    {
        b.ToTable("report_share", "reporting");
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.OwnerId, x.Id });
        b.HasOne<ReportVersion>().WithMany().HasForeignKey(x =>
            new { x.TenantId, x.CompanyId, x.OwnerId, x.ReportId, x.Revision }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.OwnerId, x.ReportId, x.Revision })
            .IsUnique().HasFilter("revoked_at IS NULL");
        b.HasIndex(x => new { x.TenantId, x.TenantWide, x.PublishedAt }).HasFilter("revoked_at IS NULL");
        foreach (var property in b.Metadata.GetProperties())
            property.SetColumnName(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}
