using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    public const string ViewAllPermission = "service_orders.view_all";
    public const string OfflinePermission = "service_orders.offline";

    public static void MapServiceOrdersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/service-orders/board", GetBoardAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Get Kanban board of active service orders grouped by status");

        routes.MapPost("/v1/service-orders/{id:guid}/assign", AssignAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Assign a technician to a service order");

        routes.MapPost("/v1/service-orders/{id:guid}/status", MoveStatusAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Move service order to next valid workflow status");

        routes.MapPost("/v1/service-orders/{id:guid}/approval", ApproveAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Record customer approval or rejection of service order quote");

        routes.MapPost("/v1/service-orders/{id:guid}/complete", CompleteAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Complete service order: consume parts from stock and compute warranty");

        routes.MapPost("/v1/service-orders/{id:guid}/deliver", DeliverAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Deliver completed service order and post payments/receivables");

        routes.MapPost("/v1/service-orders/{id:guid}/cancel", CancelAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Cancel service order and release/return parts");

        routes.MapCrudResource("/v1/service-orders", OrderSpec, "ServiceOrders");
        routes.MapCrudResource("/v1/service-order-questions", QuestionSpec, "ServiceOrderQuestions");
    }
}
