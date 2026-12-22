using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed record ReportVersion(Guid TenantId, Guid CompanyId, Guid OwnerId, Guid ReportId, int Revision,
    Guid OperationId, string Name, string[] Columns, string GroupBy, DateOnly DateFrom, DateOnly DateTo,
    Guid? StoreId, DateTime CreatedAt) : ICompanyRow;

internal sealed class ReportVersionConfiguration : IEntityTypeConfiguration<ReportVersion>
{
    /// <summary>Maps immutable versions of saved report definitions.</summary>
    public void Configure(EntityTypeBuilder<ReportVersion> b)
    {
        b.ToTable("report_version", "reporting", t => t.HasCheckConstraint("ck_report_definition",
            "revision > 0 AND date_from <= date_to AND cardinality(columns) BETWEEN 1 AND 5 AND group_by IN ('none','day','month') AND length(trim(name)) > 0"));
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.OwnerId, x.ReportId, x.Revision });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.OwnerId, x.OperationId }).IsUnique();
        b.HasOne<CompanyUser>().WithMany().HasForeignKey(x => new { x.OwnerId, x.TenantId, x.CompanyId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Store>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Name).HasMaxLength(100);
        foreach (var property in b.Metadata.GetProperties())
            property.SetColumnName(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}
