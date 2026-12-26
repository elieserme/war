using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    public static void MapPlatformAuthAccountsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        group.MapGet("/access-audit", AccessAuditAsync)
            .WithSummary("List account access events by cursor")
            .Produces<JsonObject>();

        group.MapPost("/auth/reset-factor", ResetFactorAsync)
            .WithSummary("Reset another platform operator's authenticator")
            .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/auth/recover", RecoverAsync)
            .WithSummary("Use a recovery code to set up a replacement authenticator")
            .Produces<JsonObject>();

        group.MapGet("/auth/me", GetMeAsync)
            .WithSummary("Get current authenticated platform account")
            .Produces<JsonObject>();

        group.MapPut("/auth/password", ChangePasswordAsync)
            .WithSummary("Change password of the current platform account and revoke other sessions")
            .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/auth/refresh", RefreshAsync)
            .WithSummary("Rotate platform refresh token and issue a new access token")
            .Produces<JsonObject>();

        group.MapPost("/auth/signout", SignoutAsync)
            .WithSummary("Revoke platform session family by refresh token")
            .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/auth/verify", VerifyTotpAsync)
            .WithSummary("Verify platform MFA TOTP code and issue session tokens")
            .Produces<JsonObject>();

        group.MapGet("/accounts", ListAccountsAsync)
            .WithSummary("List all platform accounts (operator only)")
            .Produces<JsonArray>();

        group.MapPost("/accounts", CreateAccountAsync)
            .WithSummary("Create a new operator or partner platform account (operator only)")
            .Produces<JsonObject>(StatusCodes.Status201Created);

        group.MapPut("/accounts/{id:guid}", UpdateAccountAsync)
            .WithSummary("Update platform account name (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/accounts/{id:guid}/block", BlockAccountAsync)
            .WithSummary("Block a platform account and revoke its sessions (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/accounts/{id:guid}/unblock", UnblockAccountAsync)
            .WithSummary("Unblock a platform account (operator only)")
            .Produces<JsonObject>();

        group.MapPost("/accounts/{id:guid}/reset-mfa", ResetAccountMfaAsync)
            .WithSummary("Reset MFA for a platform account and revoke its sessions (operator only)")
            .Produces<JsonObject>();
    }
}
