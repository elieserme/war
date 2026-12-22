using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal static class SalesModel
{
    /// <summary>Maps sales, payments and register records.</summary>
    public static void Configure(ModelBuilder model)
    {
        // Applies sales scope and key conventions to the mapped table.
        EntityTypeBuilder<T> Row<T>(string name) where T : FinanceRow
        {
            var b = model.Entity<T>();
            b.ToTable(name, "sales");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            return b;
        }
        // Constrains the sales relationship to its parent scope.
        void Ref<T,U>(string column) where T : FinanceRow where U : class =>
            model.Entity<T>().HasOne<U>().WithMany().HasForeignKey("TenantId","CompanyId",column).OnDelete(DeleteBehavior.Restrict);
        var shift = Row<CashSession>("cash_session");
        Ref<CashSession, Store>("StoreId");
        Ref<CashSession, FinanceAccount>("FinancialAccountId");
        shift.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.OperatorId }).IsUnique().HasFilter("status = 'open'");
        shift.HasIndex(x => new { x.TenantId, x.CompanyId, x.FinancialAccountId }).IsUnique().HasFilter("status = 'open'");
        shift.ToTable(b => b.HasCheckConstraint("ck_session", "opening_amount >= 0 AND opening_amount + supplies + cash_sales >= withdrawals + refunds"));
        var sale = Row<Sale>("sale");
        sale.HasOne<Warehouse>().WithMany().HasForeignKey("TenantId","CompanyId","StoreId","WarehouseId")
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        Ref<Sale, Partner>("CustomerId");
        Ref<Sale, PaymentTerm>("PaymentTermId");
        Ref<Sale, CashSession>("CashSessionId");
        sale.HasIndex(x => new { x.TenantId, x.CompanyId, x.ProvisionalCode, x.StoreId })
            .HasFilter("provisional_code IS NOT NULL");
        sale.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique();
        sale.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.SellerId, x.Status });
        sale.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.IssueDate })
            .HasDatabaseName("ix_sale_completed_by_store_date")
            .HasFilter("status = 'completed' AND service_order_id IS NULL");
        sale.Property(x => x.Lines).HasColumnType("jsonb");
        sale.Property(x => x.Payments).HasColumnType("jsonb");
        sale.ToTable(b => b.HasCheckConstraint("ck_sale_total", "total = subtotal - discount_amount + freight_amount + other_amount AND total >= returned_amount AND returned_amount >= 0"));
        var ret = Row<SaleReturn>("sale_return");
        ret.Property(x => x.Lines).HasColumnType("jsonb");
        Ref<SaleReturn, Sale>("SaleId");
        Ref<SaleReturn, CashSession>("CashSessionId");
        Ref<FinanceTitle, Sale>("SaleId");
        Ref<CashEntry, Sale>("SaleId");
        Ref<CashEntry, CashSession>("CashSessionId");
        model.Entity<FinanceTitle>().HasIndex(x => new { x.TenantId, x.CompanyId, x.SaleId }).IsUnique();
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "sales"))
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(decimal))
                {
                    p.SetPrecision(18);
                    p.SetScale(p.Name == "DiscountPercent" ? 4 : 2);
                }
            }
    }
}
