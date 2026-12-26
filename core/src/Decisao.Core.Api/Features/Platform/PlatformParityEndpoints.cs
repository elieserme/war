namespace Decisao.Core.Api.Features.Platform;

public static class PlatformParityEndpoints
{
    public static void MapPlatformParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPlatformAuthAccountsEndpoints();
        routes.MapPlatformTenantsUsersEndpoints();
        routes.MapPlatformBillingPartnersEndpoints();
        routes.MapPlatformSupportFiscalEndpoints();
    }
}
