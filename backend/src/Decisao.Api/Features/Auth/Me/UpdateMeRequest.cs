namespace Decisao.Api.Features.Auth.Me;

/// <summary>PUT /v1/auth/me: the profile of the user (a locale left out is kept)</summary>
public sealed class UpdateMeRequest
{
    public string? Name { get; init; }
    public string? Phone { get; init; }
    public string? Locale { get; init; }
}
