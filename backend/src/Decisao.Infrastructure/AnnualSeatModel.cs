using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

// Terms are supplied by the platform. Only the paying company sees prices.
internal sealed record AnnualSeatCycle(Guid TenantId, Guid CompanyId, DateOnly StartDate, DateOnly RenewalDate,
    decimal AnnualUnitPrice) : ICompanyRow;

// Tenant-wide capacity without amounts. OperationId is stable across retries.
internal sealed record SeatAddon(Guid TenantId, Guid CompanyId, Guid OperationId, DateOnly StartDate,
    DateOnly RenewalDate, DateOnly ActivationDate, int Quantity, Guid? InvoiceId) : ICompanyRow;

internal sealed class AnnualSeatModel : IEntityTypeConfiguration<AnnualSeatCycle>, IEntityTypeConfiguration<SeatAddon>
{
    /// <summary>Maps the annual pricing cycle that governs additional seats.</summary>
    public void Configure(EntityTypeBuilder<AnnualSeatCycle> b)
    {
        b.ToTable("annual_seat_cycle", "saas", t => t.HasCheckConstraint("ck_annual_seat_cycle",
            "annual_unit_price > 0 AND renewal_date = (start_date + INTERVAL '1 year')::date"));
        b.HasKey(x => new { x.TenantId, x.StartDate });
        b.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.StartDate, x.RenewalDate });
        b.HasOne<Subscription>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.AnnualUnitPrice).HasPrecision(18, 2);
        foreach (var p in b.Metadata.GetProperties())
            p.SetColumnName(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }

    /// <summary>Maps purchased capacity and its link to the billing cycle.</summary>
    public void Configure(EntityTypeBuilder<SeatAddon> b)
    {
        b.ToTable("seat_addon", "saas", t => t.HasCheckConstraint("ck_seat_addon",
            "quantity > 0 AND activation_date >= start_date AND activation_date < renewal_date"));
        b.HasKey(x => new { x.TenantId, x.OperationId });
        b.HasIndex(x => new { x.TenantId, x.RenewalDate, x.ActivationDate });
        b.HasOne<AnnualSeatCycle>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StartDate, x.RenewalDate })
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.StartDate, x.RenewalDate })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BillingInvoice>().WithOne().HasForeignKey<SeatAddon>(x => new { x.TenantId, x.CompanyId, x.InvoiceId })
            .OnDelete(DeleteBehavior.Restrict);
        foreach (var p in b.Metadata.GetProperties())
            p.SetColumnName(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
