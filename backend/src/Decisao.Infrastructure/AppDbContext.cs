using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Decisao.Infrastructure;

// Populated by an authenticated application boundary, never from an HTTP request body.
public sealed record CompanyScope(Guid TenantId, Guid CompanyId, Guid ActorId, Guid CorrelationId);

public sealed class AppDbContext : DbContext
{
    internal CompanyScope Scope { get; private set; }
    /// <summary>Creates a context with the supplied database options and execution scope.</summary>
    internal AppDbContext(DbContextOptions<AppDbContext> options, CompanyScope scope) : base(options)
        => Scope = scope;

    /// <summary>Selects the scope used by subsequent scoped database operations.</summary>
    internal void SelectScope(CompanyScope scope) => Scope = scope;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    /// <summary>Installs the context's persistence configuration and interceptors.</summary>
    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.AddInterceptors(new ScopeAuditInterceptor());

    /// <summary>Composes the entity mappings used by runtime queries and EF migrations.</summary>
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        BillingModel.Configure(model);
        PlatformIdentity.Configure(model);
        model.Entity<MonthlyRestore>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<MonthlyCancellation>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<MonthlyContract>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<MonthlyPeriod>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<BusinessTrial>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<Subscription>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<AnnualSeatCycle>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<SeatAddon>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<SeatClaim>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<SeatReservation>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<BillingInvoice>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<RefundDismissal>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<RefundNotice>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<RefundCredit>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<PaymentRefund>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<ApprovedPayment>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        IdentityModel.Configure(model);
        CatalogModel.Configure(model);
        InventoryModel.Configure(model);
        PurchasingModel.Configure(model);
        ServiceModel.Configure(model);
        FiscalModel.Configure(model);
        TaxModel.Configure(model);
        IssuanceModel.Configure(model);
        SalesModel.Configure(model);
        FinanceModel.Configure(model);
        model.Entity<PartnerCatalog>().HasQueryFilter(x => x.TenantId == Scope.TenantId);
        model.Entity<Tenant>().HasQueryFilter(x => x.Id == Scope.TenantId);
        model.Entity<Company>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.Id == Scope.CompanyId);
        model.Entity<Store>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<Warehouse>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<LateSaleApproval>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<ReportShare>().HasQueryFilter(x => x.TenantId == Scope.TenantId &&
            x.CompanyId == Scope.CompanyId && x.OwnerId == Scope.ActorId);
        model.Entity<ReportVersion>().HasQueryFilter(x => x.TenantId == Scope.TenantId &&
            x.CompanyId == Scope.CompanyId && x.OwnerId == Scope.ActorId);
        model.Entity<PeriodChange>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
        model.Entity<Revision>().HasQueryFilter(x => x.TenantId == Scope.TenantId && x.CompanyId == Scope.CompanyId);
    }
}

public sealed class DesignFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    /// <summary>Creates the design-time context used by EF tooling.</summary>
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("DECISAO_MIGRATIONS"))
            .Options, new(Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty));
}
