namespace Decisao.Api.Features.Auth.Refresh;

/// <summary>POST /v1/auth/refresh: the refresh token of the session</summary>
public sealed class RefreshRequest
{
    public string? RefreshToken { get; init; }
}
