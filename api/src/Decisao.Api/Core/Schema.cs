using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Core;

// Every module's tables, in one model (one database, every company)
public static class Schema
{
    public static void Configure(ModelBuilder model)
    {
        Auth.AuthSchema.Configure(model);
        Registers.RegistersSchema.Configure(model);
        Stock.StockSchema.Configure(model);
        Finance.FinanceSchema.Configure(model);
        Sales.SalesSchema.Configure(model);
        Purchases.PurchasesSchema.Configure(model);
        Service.ServiceSchema.Configure(model);
        Mail.EmailOutbox.Configure(model);
    }
}
