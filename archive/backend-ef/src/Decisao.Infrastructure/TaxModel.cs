using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal static class TaxModel
{
    /// <summary>Maps tax rule revisions and calculation history.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var rule = model.Entity<RuleVersion>();
        rule.ToTable("rule_version","tax", b => b.HasCheckConstraint("ck_validity",
            "version > 0 AND (valid_until IS NULL OR valid_until > valid_from)"));
        rule.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        rule.HasOne<Issuer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);
        rule.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Selector, x.ValidFrom }).IsUnique();
        rule.Property(x => x.Policy).HasColumnType("jsonb");
        var item = model.Entity<CalculationItem>();
        item.ToTable("calculation_item","tax");
        item.HasKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        item.HasOne<RuleVersion>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.RuleId })
            .OnDelete(DeleteBehavior.Restrict);
        item.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.ProductId })
            .OnDelete(DeleteBehavior.Restrict);
        item.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Competence });
        item.Property(x => x.Snapshot).HasColumnType("jsonb");
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "tax"))
            foreach (var p in entity.GetProperties())
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
