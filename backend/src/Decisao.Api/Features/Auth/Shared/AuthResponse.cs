namespace Decisao.Api.Features.Auth.Shared;

public sealed record UserView(Guid Id, string Name, string Email, string? Phone, string Locale, string? AvatarUrl,
    string? AvatarThumbUrl);

public sealed record CompanyView(string Id, string Cnpj, string LegalName, string TradeName, string? LogoUrl,
    string? LogoThumbUrl);

public sealed record CompanyChoice(string TenantId, string Cnpj, string TradeName, IReadOnlyList<string> Roles);

/// <summary>The tokens of a session with the user, the company and what the user may do there (02 §5.4)</summary>
public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserView User,
    CompanyView Company,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<CompanyChoice> Companies);
