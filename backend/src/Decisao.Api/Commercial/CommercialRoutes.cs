using Decisao.Api.Auth;
using Decisao.Domain.Commercial;

namespace Decisao.Api.Commercial;

internal static class CommercialRoutes
{
    /// <summary>Maps commercial endpoints to the scoped catalog service.</summary>
    internal static void MapCommercial(this RouteGroupBuilder api)
    {
        // Installs the common operations for one catalog resource.
        void Resource<T>(string route, string permission, Func<CatalogService, Task<IResult>> list) where T : CatalogRow
        {
            var group = api.MapGroup("/" + route);
            group.MapGet("", (AuthFlow f) => f.Commercial.Catalog.List(permission, list));
            group.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Catalog.Get<T>(id, permission));
            group.MapPost("", (AuthFlow f, T body) => f.Commercial.Catalog.Write(body, null, permission));
            group.MapPut("/{id:guid}", (AuthFlow f, Guid id, T body) => f.Commercial.Catalog.Write(body, id, permission));
            group.MapDelete("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Catalog.Remove<T>(id, permission));
        }
        api.MapInventory();
        api.MapPurchasing();
        api.MapFinance();
        api.MapSales();
        api.MapWorkOrders();
        Resource<ServiceOrderQuestion>("service-order-questions", "service_order_questions", c => c.ServiceOrderQuestions());
        Resource<ContractTemplate>("contract-templates", "contract_templates", c => c.ContractTemplates());
        Resource<PaymentMethod>("payment-methods", "payment_methods", c => c.PaymentMethods());
        Resource<PaymentTerm>("payment-terms", "payment_terms", c => c.PaymentTerms());
        Resource<Unit>("units", "units", c => c.Units());
        Resource<Category>("product-categories", "categories", c => c.Categories());
        Resource<Brand>("brands", "brands", c => c.Brands());
        Resource<Color>("colors", "colors", c => c.Colors());
        Resource<Size>("sizes", "products", c => c.Sizes());
        Resource<Product>("products", "products", c => c.Products());
        Resource<Variant>("variants", "products", c => c.Variants());
        Resource<Package>("packages", "products", c => c.Packages());
        Resource<Barcode>("barcodes", "products", c => c.Barcodes());
        Resource<PriceList>("price-lists", "products", c => c.PriceLists());
        Resource<Price>("prices", "products", c => c.Prices());
        api.MapPost("/partners/share/{document}", (AuthFlow f, string document) => f.SharePartners(document));
        Resource<Partner>("partners", "partners", c => c.Partners());
        api.MapGet("/product-categories/tree", (AuthFlow f) => f.Commercial.Catalog.CategoryTree());
        api.MapGet("/products/lookup", (AuthFlow f, string? code) => f.Commercial.Catalog.Lookup(code));
        api.MapPost("/products/{id:guid}/grid", (AuthFlow f, Guid id, GridInput input) => f.Commercial.Catalog.Grid(id, input));
        api.MapPost("/prices/quote", (AuthFlow f, QuoteInput input) => f.Commercial.Pricing.Quote(input)).WithMetadata(new AllowedDuringBillingHold());
        api.MapGet("/sync/devices", (AuthFlow f) => f.Commercial.Sync.ListDevices());
        api.MapGet("/sync/devices/{id:guid}", (Guid id, AuthFlow f) => f.Commercial.Sync.Device(id, false));
        api.MapDelete("/sync/devices/{id:guid}", (Guid id, AuthFlow f) => f.Commercial.Sync.Device(id, true));
        api.MapPut("/sync/devices/{id:guid}", (Guid id, DeviceInput body, AuthFlow f) => f.Commercial.Sync.RegisterDevice(id, body)).WithMetadata(new AllowedDuringBillingHold());
        api.MapGet("/sync/changes", (AuthFlow f) => f.Commercial.Sync.Changes());
    }
}
