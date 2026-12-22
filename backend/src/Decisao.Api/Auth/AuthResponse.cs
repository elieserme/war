namespace Decisao.Api.Features.Auth.Shared;

public sealed record UserView(Guid Id, string Name, string Email, string? Phone, string Locale, bool MfaEnabled,
    string? AvatarUrl, string? AvatarThumbUrl);

/// <summary>
/// The password is right and the account has the second factor: the code goes to
/// POST /v1/auth/mfa/verify with this challenge (a token of 5 minutes)
/// </summary>
public sealed record MfaChallenge(bool MfaRequired, string Challenge, DateTime ChallengeExpiresAt);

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
    IReadOnlyList<CompanyChoice> Companies,
    IReadOnlyList<Guid> Stores);
