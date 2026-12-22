using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal static class FinanceModel
{
    /// <summary>Maps financial accounts, obligations and ledger records.</summary>
    internal static void Configure(ModelBuilder model)
    {
        // Applies the common finance row scope and key conventions.
        EntityTypeBuilder<T> Row<T>(string name) where T : FinanceRow
        {
            var b = model.Entity<T>();
            b.ToTable(name, "finance");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
            return b;
        }
        // Constrains the related financial record to its parent scope.
        void Ref<T,U>(EntityTypeBuilder<T> b, string column) where T : class where U : class =>
            b.HasOne<U>().WithMany().HasForeignKey("TenantId", "CompanyId", column).OnDelete(DeleteBehavior.Restrict);
        var account = Row<FinanceAccount>("account");
        Ref<FinanceAccount, Store>(account, "StoreId");
        Ref<PaymentMethod, FinanceAccount>(model.Entity<PaymentMethod>(), "FinancialAccountId");
        var category = Row<FinanceCategory>("category");
        Ref<FinanceCategory, FinanceCategory>(category, "ParentId");
        category.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        Ref<Purchase, FinanceCategory>(model.Entity<Purchase>(), "FinancialCategoryId");
        model.Entity<Purchase>().Property(x => x.FinancialCategoryId).HasColumnName("financial_category_id");
        Row<CostCenter>("cost_center").HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        var t = Row<FinanceTitle>("title");
        Ref<FinanceTitle, Purchase>(t, "ReceiptId");
        Ref<FinanceTitle, Store>(t, "StoreId");
        Ref<FinanceTitle, Partner>(t, "PartnerId");
        Ref<FinanceTitle, FinanceCategory>(t, "CategoryId");
        Ref<FinanceTitle, CostCenter>(t, "CostCenterId");
        t.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique();
        t.HasIndex(x => new { x.TenantId, x.CompanyId, x.ReceiptId }).IsUnique();
        t.ToTable(b => b.HasCheckConstraint("ck_title", "total_amount > 0 AND kind IN ('payable','receivable')"));
        var i = Row<Installment>("installment");
        Ref<Installment, FinanceTitle>(i, "TitleId");
        Ref<Installment, PaymentMethod>(i, "PaymentMethodId");
        i.HasIndex(x => new { x.TenantId, x.CompanyId, x.TitleId, x.Number }).IsUnique();
        i.HasIndex(x => new { x.TenantId, x.CompanyId, x.DueDate });
        i.ToTable(b => b.HasCheckConstraint("ck_installment", "amount > 0 AND paid >= 0 AND credited >= 0 AND paid + credited <= amount AND (NOT cancelled OR paid = 0)"));
        var e = Row<CashEntry>("cash_entry");
        Ref<CashEntry, FinanceAccount>(e, "AccountId");
        Ref<CashEntry, Installment>(e, "InstallmentId");
        Ref<CashEntry, PaymentMethod>(e, "PaymentMethodId");
        Ref<CashEntry, FinanceCategory>(e, "CategoryId");
        Ref<CashEntry, CostCenter>(e, "CostCenterId");
        Ref<CashEntry, CashEntry>(e, "ReversalOf");
        e.HasIndex(x => new { x.TenantId, x.CompanyId, x.ReversalOf }).IsUnique();
        e.HasIndex(x => new { x.TenantId, x.CompanyId, x.OperationId });
        e.HasIndex(x => new { x.TenantId, x.CompanyId, x.AccountId, x.Date });
        e.ToTable(b => b.HasCheckConstraint("ck_cash", "delta <> 0 AND principal > 0 AND interest >= 0 AND fine >= 0 AND discount >= 0 AND fee >= 0"));
        var bank = Row<BankLine>("bank_line");
        Ref<BankLine, FinanceAccount>(bank, "AccountId");
        Ref<BankLine, CashEntry>(bank, "EntryId");
        bank.HasIndex(x => new { x.TenantId, x.CompanyId, x.AccountId, x.FitId }).IsUnique();
        bank.HasIndex(x => new { x.TenantId, x.CompanyId, x.EntryId }).IsUnique();
        var pair = Row<LedgerPair>("ledger_pair");
        Ref<LedgerPair, Store>(pair, "StoreId");
        pair.HasIndex(x => new { x.TenantId, x.CompanyId, x.EventId, x.Kind, x.Debit, x.Credit }).IsUnique();
        pair.ToTable(b => b.HasCheckConstraint("ck_pair", "amount > 0 AND debit <> credit"));
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "finance"))
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if (p.ClrType == typeof(decimal)) { p.SetPrecision(18); p.SetScale(2); }
            }
    }
}
