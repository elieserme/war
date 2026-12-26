using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private const string SalesViewAllPermission = "sales.view_all";
    private const string ServiceOrdersViewAllPermission = "service_orders.view_all";

    private static bool CanAccessReport(CallerContext caller, ReportCatalogEntry entry) => entry.Id switch
    {
        "stock-valuation" => caller.Can("reports.stock") && caller.Can(ProductsEndpoints.ViewCostPermission),
        "cash-session" => caller.Can("cash_sessions.open") || caller.Can(CashSessionsEndpoints.ReadAllPermission),
        _ => caller.Can(entry.Permission)
    };

    private static void RequireReportAccess(CallerContext caller, ReportCatalogEntry entry)
    {
        if (entry.Id == "stock-valuation")
        {
            caller.Require("reports.stock");
            caller.Require(ProductsEndpoints.ViewCostPermission);
            return;
        }
        if (entry.Id == "cash-session")
        {
            if (!CanAccessReport(caller, entry))
                throw ProblemException.Forbidden("forbidden", "Permissão necessária: cash_sessions.open ou cash_sessions.read_all.");
            return;
        }
        caller.Require(entry.Permission);
    }
}
