using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Riok.Mapperly.Abstractions;

namespace Decisao.Core.Api.Features.Auth;

// ---- Requests (validated by .NET 10 AddValidation() source generator + domain checks)

public sealed record SignupUserDto(
    [property: Required, StringLength(255)] string Name,
    [property: Required, EmailAddress, StringLength(255)] string Email,
    [property: Required] string Password,
    [property: StringLength(30)] string? Phone,
    bool AcceptTerms);

public sealed record SignupAddressDto(
    [property: StringLength(8)] string? ZipCode,
    [property: StringLength(255)] string? Street,
    [property: StringLength(255)] string? Number,
    [property: StringLength(255)] string? Complement,
    [property: StringLength(255)] string? District,
    [property: StringLength(255)] string? City,
    [property: StringLength(7)] string? CityIbgeCode,
    [property: StringLength(2)] string? State);

public sealed record SignupCompanyDto(
    [property: Required] string Cnpj,
    [property: Required, StringLength(255)] string LegalName,
    [property: Required, StringLength(255)] string TradeName,
    string? TaxRegime,
    [property: StringLength(255)] string? StateRegistration,
    [property: EmailAddress, StringLength(255)] string? Email,
    [property: StringLength(30)] string? Phone,
    SignupAddressDto? Address);

public sealed record SignupRequest(
    [property: Required] SignupUserDto User,
    [property: Required] SignupCompanyDto Company,
    string? ReferralCode);

public sealed record SigninRequest(
    [property: Required] string Email,
    [property: Required] string Password,
    string? TenantId);

public sealed record RefreshRequest(
    [property: Required] string RefreshToken);

public sealed record SignoutRequest(string? RefreshToken);

public sealed record SwitchTenantRequest(
    [property: Required] string TenantId);

public sealed record ChangePasswordRequest(
    [property: Required] string CurrentPassword,
    [property: Required] string NewPassword);

public sealed record UpdateMeRequest(
    [property: Required, StringLength(255)] string Name,
    [property: StringLength(30)] string? Phone,
    [property: StringLength(10)] string? Locale);

public sealed record UpdateCompanyRequest(
    [property: Required, StringLength(255)] string LegalName,
    [property: Required, StringLength(255)] string TradeName,
    string? TaxRegime,
    [property: StringLength(255)] string? StateRegistration,
    [property: StringLength(255)] string? MunicipalRegistration,
    [property: EmailAddress, StringLength(255)] string? Email,
    [property: StringLength(30)] string? Phone,
    [property: StringLength(8)] string? ZipCode,
    [property: StringLength(255)] string? Street,
    [property: StringLength(255)] string? Number,
    [property: StringLength(255)] string? Complement,
    [property: StringLength(255)] string? District,
    [property: StringLength(255)] string? City,
    [property: StringLength(7)] string? CityIbgeCode,
    [property: StringLength(2)] string? State,
    [property: StringLength(20)] string? Cnae,
    [property: StringLength(255)] string? Website);

// ---- Internal DB entities (mapped at compile time by Riok.Mapperly)

public sealed class UserRow
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string PasswordHash { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public string Locale { get; init; } = "pt-BR";
    public string? AvatarPath { get; init; }
    public string? LastTenantId { get; init; }
    public int FailedLoginCount { get; init; }
    public DateTimeOffset? LockedUntil { get; init; }
    public bool Blocked { get; init; }
    public bool MfaEnabled { get; init; }
}

public sealed class CompanyRow
{
    public string Id { get; init; } = string.Empty;
    public string LegalName { get; init; } = string.Empty;
    public string TradeName { get; init; } = string.Empty;
    public string Status { get; init; } = "active";
    public string? LogoPath { get; init; }
}

// ---- Responses

public sealed record UserSummaryResponse
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("email")] public string Email { get; init; } = string.Empty;
    [JsonPropertyName("phone")] public string? Phone { get; init; }
    [JsonPropertyName("locale")] public string Locale { get; init; } = "pt-BR";
    [JsonPropertyName("mfaEnabled")] public bool MfaEnabled { get; init; }
    [JsonPropertyName("avatarUrl")] public string? AvatarUrl { get; init; }
    [JsonPropertyName("avatarThumbUrl")] public string? AvatarThumbUrl { get; init; }
}

public sealed record CompanySummaryResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("legalName")] string LegalName,
    [property: JsonPropertyName("tradeName")] string TradeName,
    [property: JsonPropertyName("logoUrl")] string? LogoUrl,
    [property: JsonPropertyName("logoThumbUrl")] string? LogoThumbUrl);

public sealed record TenantMembershipSummary(
    [property: JsonPropertyName("tenantId")] string TenantId,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("tradeName")] string TradeName,
    [property: JsonPropertyName("roles")] string[] Roles);

public sealed record AuthResponse(
    [property: JsonPropertyName("accessToken")] string AccessToken,
    [property: JsonPropertyName("accessTokenExpiresAt")] string AccessTokenExpiresAt,
    [property: JsonPropertyName("refreshToken")] string RefreshToken,
    [property: JsonPropertyName("refreshTokenExpiresAt")] string RefreshTokenExpiresAt,
    [property: JsonPropertyName("user")] UserSummaryResponse User,
    [property: JsonPropertyName("company")] CompanySummaryResponse Company,
    [property: JsonPropertyName("roles")] string[] Roles,
    [property: JsonPropertyName("permissions")] string[] Permissions,
    [property: JsonPropertyName("stores")] Guid[] Stores,
    [property: JsonPropertyName("companies")] TenantMembershipSummary[] Companies);

public sealed record MeResponse(
    [property: JsonPropertyName("user")] UserSummaryResponse User,
    [property: JsonPropertyName("company")] CompanySummaryResponse Company,
    [property: JsonPropertyName("roles")] string[] Roles,
    [property: JsonPropertyName("permissions")] string[] Permissions,
    [property: JsonPropertyName("stores")] Guid[] Stores,
    [property: JsonPropertyName("companies")] TenantMembershipSummary[] Companies);

public sealed record SessionResponse(
    [property: JsonPropertyName("familyId")] Guid FamilyId,
    [property: JsonPropertyName("companyId")] string CompanyId,
    [property: JsonPropertyName("companyName")] string CompanyName,
    [property: JsonPropertyName("startedAt")] string StartedAt,
    [property: JsonPropertyName("lastUsedAt")] string LastUsedAt,
    [property: JsonPropertyName("expiresAt")] string ExpiresAt,
    [property: JsonPropertyName("userAgent")] string UserAgent,
    [property: JsonPropertyName("ip")] string Ip,
    [property: JsonPropertyName("current")] bool Current);

public sealed record CompanyDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("legalName")] string LegalName,
    [property: JsonPropertyName("tradeName")] string TradeName,
    [property: JsonPropertyName("taxRegime")] string TaxRegime,
    [property: JsonPropertyName("stateRegistration")] string? StateRegistration,
    [property: JsonPropertyName("municipalRegistration")] string? MunicipalRegistration,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("phone")] string? Phone,
    [property: JsonPropertyName("zipCode")] string? ZipCode,
    [property: JsonPropertyName("street")] string? Street,
    [property: JsonPropertyName("number")] string? Number,
    [property: JsonPropertyName("complement")] string? Complement,
    [property: JsonPropertyName("district")] string? District,
    [property: JsonPropertyName("city")] string? City,
    [property: JsonPropertyName("cityIbgeCode")] string? CityIbgeCode,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("cnae")] string? Cnae,
    [property: JsonPropertyName("website")] string? Website,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

/// <summary>
/// Compile-time DTO mapper via Riok.Mapperly (zero runtime reflection).
/// </summary>
[Mapper]
public static partial class AuthMapper
{
    public static UserSummaryResponse ToSummary(UserRow row, string? avatarUrl = null, string? avatarThumbUrl = null) =>
        MapUser(row) with { AvatarUrl = avatarUrl, AvatarThumbUrl = avatarThumbUrl };

    [MapperIgnoreSource(nameof(UserRow.PasswordHash))]
    [MapperIgnoreSource(nameof(UserRow.Blocked))]
    [MapperIgnoreSource(nameof(UserRow.AvatarPath))]
    [MapperIgnoreSource(nameof(UserRow.LastTenantId))]
    [MapperIgnoreSource(nameof(UserRow.FailedLoginCount))]
    [MapperIgnoreSource(nameof(UserRow.LockedUntil))]
    [MapperIgnoreTarget(nameof(UserSummaryResponse.AvatarUrl))]
    [MapperIgnoreTarget(nameof(UserSummaryResponse.AvatarThumbUrl))]
    private static partial UserSummaryResponse MapUser(UserRow row);

    public static CompanySummaryResponse ToSummary(CompanyRow row, string? logoUrl = null, string? logoThumbUrl = null) =>
        new(row.Id, row.Id, row.LegalName, row.TradeName, logoUrl, logoThumbUrl);
}
