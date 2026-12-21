using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed record LateSaleApproval(Guid TenantId, Guid CompanyId, Guid Id, Guid SaleId, Guid StoreId,
    Guid SellerId, Guid ReviewerId, DateOnly OriginalDate, DateOnly PostingDate, decimal Amount,
    string Fingerprint, string Reason, int Revision, DateTime ApprovedAt, Guid? CashAccountId) : ICompanyRow;

internal sealed class LateSaleConfiguration : IEntityTypeConfiguration<LateSaleApproval>
{
    /// <summary>Maps the late-sale decision to its original transaction and accounting scope.</summary>
    public void Configure(EntityTypeBuilder<LateSaleApproval> b)
    {
        b.ToTable("late_sale_approval", "ledger", t => t.HasCheckConstraint("ck_late_sale",
            "posting_date > original_date AND amount > 0 AND revision > 0 AND length(trim(reason)) > 0"));
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.SaleId, x.Revision }).IsUnique();
        b.HasOne<Store>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Decisao.Domain.Commercial.FinanceAccount>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.CompanyId, x.CashAccountId }).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Reason).HasMaxLength(500);
        foreach (var property in b.Metadata.GetProperties())
            property.SetColumnName(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}
