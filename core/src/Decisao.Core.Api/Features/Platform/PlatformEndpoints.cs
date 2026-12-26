using Decisao.Core.Api.Features.Billing;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformEndpoints
{
    public static void MapPlatformEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        group.MapPost("/auth/signin", SigninAsync)
            .WithSummary("Authenticate a platform operator or partner")
            .Produces<PlatformChallenge>();

        group.MapGet("/companies", ListCompaniesAsync)
            .WithSummary("List all tenant companies across the platform (operator only)")
            .Produces<PlatformCompanyItem[]>();

        group.MapGet("/plans", ListAllPlansAsync)
            .WithSummary("List all billing plans including private/inactive (operator only)")
            .Produces<BillingPlanResponse[]>();

        group.MapPost("/plans", CreatePlanAsync)
            .WithSummary("Create a new billing plan (operator only)")
            .Produces<BillingPlanResponse>(StatusCodes.Status201Created);

        group.MapPut("/plans/{id:guid}", UpdatePlanAsync)
            .WithSummary("Update an existing billing plan (operator only)")
            .Produces<BillingPlanResponse>();
    }
}
