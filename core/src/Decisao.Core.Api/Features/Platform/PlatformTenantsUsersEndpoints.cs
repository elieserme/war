using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    public static void MapPlatformTenantsUsersEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        group.MapGet("/companies/{id}", GetCompanyAsync)
            .WithSummary("Get detailed company info with subscription, invoices, and members (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/companies/{id}/block", BlockCompanyAsync)
            .WithSummary("Block/suspend a company with reason and revoke active sessions (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/companies/{id}/unblock", UnblockCompanyAsync)
            .WithSummary("Unblock a suspended company (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/companies/{id}/credits", GrantCreditAsync)
            .WithSummary("Grant billing credit to a company and reprice open invoices (operator only)")
            .Produces<JsonObject>();

        group.MapPut("/companies/{id}/partner", SetCompanyPartnerAsync)
            .WithSummary("Link or unlink a partner on a company subscription (operator only)")
            .Produces(StatusCodes.Status204NoContent);

        group.MapPut("/companies/{id}/subscription/discount", SetDiscountAsync)
            .WithSummary("Set or remove subscription percentage discount for a company (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/companies/{id}/subscription/plan", SetCompanyPlanAsync)
            .WithSummary("Change company subscription plan immediately (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/companies/{id}/subscription/trial", ExtendTrialAsync)
            .WithSummary("Extend a company's free trial end date (operator only)")
            .Produces<JsonObject>();

        group.MapGet("/users", ListUsersAsync)
            .WithSummary("List all platform users across companies (operator only)")
            .Produces<JsonArray>();

        group.MapGet("/users/{id:guid}", GetUserAsync)
            .WithSummary("Get user details with active sessions and company memberships (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/block", BlockUserAsync)
            .WithSummary("Block a user account and revoke all sessions (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/unblock", UnblockUserAsync)
            .WithSummary("Unblock a user account (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/reset-mfa", ResetUserMfaAsync)
            .WithSummary("Disable user MFA, revoke sessions, and notify by email (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/signout", SignOutUserAsync)
            .WithSummary("Revoke all active sessions of a user (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/enable-social-login", EnableUserSocialLoginAsync)
            .WithSummary("Re-enable social login (Google/Apple) for a user (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/users/{id:guid}/disable-social-login", DisableUserSocialLoginAsync)
            .WithSummary("Disable social login, unlink identities, and revoke sessions for a user (operator only)")
            .Produces<JsonObject>();
    }
}
