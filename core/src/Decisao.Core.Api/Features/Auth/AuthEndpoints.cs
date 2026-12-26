namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/auth").WithTags("Auth");

        group.MapPost("/signup", SignupAsync).WithSummary("Register a new company and owner user");
        group.MapPost("/signin", SigninAsync).WithSummary("Authenticate with e-mail and password");
        group.MapPost("/refresh", RefreshAsync).WithSummary("Rotate refresh token and issue new access token");
        group.MapPost("/signout", SignoutAsync).WithSummary("Revoke current or specified session");
        group.MapGet("/me", GetMeAsync).WithSummary("Get current authenticated user and company");
        group.MapPut("/me", UpdateMeAsync).WithSummary("Update current user profile");
        group.MapPost("/change-password", ChangePasswordAsync).WithSummary("Change password of authenticated user");
        group.MapPost("/switch-tenant", SwitchTenantAsync).WithSummary("Switch active company and issue new tokens");
        group.MapGet("/sessions", ListSessionsAsync).WithSummary("List active sessions of authenticated user");
        group.MapDelete("/sessions/{familyId:guid}", EndSessionAsync).WithSummary("Revoke a specific session family");

        MapCompanyGroup(routes);
        routes.MapPost("/v1/companies", AddCompanyAsync).WithTags("Company")
            .WithSummary("Create a company in the billing owner's tenant")
            .Produces<TenantMembershipSummary>(201).ProducesProblem(403).ProducesProblem(409);
        var company = routes.MapGroup("/v1/companies/current").WithTags("Company");
        company.MapGet("", GetCurrentCompanyAsync).WithSummary("Get current company details");
        company.MapPut("", UpdateCurrentCompanyAsync).WithSummary("Update current company details");
    }
}
