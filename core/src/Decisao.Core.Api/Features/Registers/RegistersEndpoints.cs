using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static void MapRegistersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapCrudResource("/v1/colors", ColorSpec, "Colors");
        routes.MapCrudResource("/v1/units", UnitSpec, "Units");
        routes.MapCrudResource("/v1/brands", BrandSpec, "Brands");
        routes.MapPut("/v1/stores/{id:guid}/image", UploadStoreImageAsync)
            .WithTags("Stores").WithSummary("Upload or replace store image").Produces<JsonObject>();
        routes.MapDelete("/v1/stores/{id:guid}/image", DeleteStoreImageAsync)
            .WithTags("Stores").WithSummary("Remove store image").Produces(StatusCodes.Status204NoContent);
        routes.MapCrudResource("/v1/stores", StoreSpec, "Stores");
        routes.MapCrudResource("/v1/warehouses", WarehouseSpec, "Warehouses");

        routes.MapGet("/v1/product-categories/tree", GetCategoryTreeAsync)
            .WithTags("ProductCategories")
            .WithSummary("Get hierarchical product category tree").Produces<JsonArray>();
        routes.MapPut("/v1/product-categories/{id:guid}/image", UploadCategoryImageAsync)
            .WithTags("ProductCategories").WithSummary("Upload or replace product category image").Produces<JsonObject>();
        routes.MapDelete("/v1/product-categories/{id:guid}/image", DeleteCategoryImageAsync)
            .WithTags("ProductCategories").WithSummary("Remove product category image").Produces(StatusCodes.Status204NoContent);
        routes.MapCrudResource("/v1/product-categories", ProductCategorySpec, "ProductCategories");

        routes.MapCrudResource("/v1/payment-methods", PaymentMethodSpec, "PaymentMethods");
        routes.MapCrudResource("/v1/payment-terms", PaymentTermSpec, "PaymentTerms");
        routes.MapCrudResource("/v1/cost-centers", CostCenterSpec, "CostCenters");
        routes.MapCrudResource("/v1/financial-categories", FinancialCategorySpec, "FinancialCategories");
        routes.MapCrudResource("/v1/financial-accounts", FinancialAccountSpec, "FinancialAccounts");
    }
}
