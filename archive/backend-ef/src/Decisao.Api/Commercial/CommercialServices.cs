namespace Decisao.Api.Commercial;

/// <summary>Builds the services used by an operation against the same authenticated database transaction.</summary>
internal sealed class CommercialServices(CommercialContext context)
{
    private FinanceService? finance;
    internal FinanceService Finance => finance ??= new(context);

    private InventoryService? inventory;
    internal InventoryService Inventory => inventory ??= new(context);

    private CatalogService? catalog;
    internal CatalogService Catalog => catalog ??= new(context, Finance);

    private PurchasingService? purchasing;
    internal PurchasingService Purchasing => purchasing ??= new(context, Catalog, Finance, Inventory);

    private SalesReportService? reports;
    internal SalesReportService Reports => reports ??= new(context);

    private SalePricingService? pricing;
    internal SalePricingService Pricing => pricing ??= new(context);

    private SalesService? sales;
    internal SalesService Sales => sales ??= new(context, Pricing, Finance, Inventory);

    private WorkOrderService? workOrder;
    internal WorkOrderService WorkOrder => workOrder ??= new(context, Finance, Inventory, Sales);

    private SyncService? sync;
    internal SyncService Sync => sync ??= new(context, Sales, WorkOrder);
}
