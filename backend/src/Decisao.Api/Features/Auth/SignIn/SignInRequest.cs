namespace Decisao.Api.Features.Auth.SignIn;

/// <summary>POST /v1/auth/signin: e-mail and password, and the company to enter (optional)</summary>
public sealed class SignInRequest
{
    public string? Email { get; init; }
    public string? Password { get; init; }
    public string? TenantId { get; init; }
}
