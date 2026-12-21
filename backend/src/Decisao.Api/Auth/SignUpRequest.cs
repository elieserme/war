namespace Decisao.Api.Features.Auth.SignUp;

public sealed class SignUpUser
{
    public string? Name { get; init; }
    public string? Email { get; init; }
    public string? Password { get; init; }
    public string? Phone { get; init; }
    public bool? AcceptTerms { get; init; }
}

public sealed class SignUpAddress
{
    public string? ZipCode { get; init; }
    public string? Street { get; init; }
    public string? Number { get; init; }
    public string? Complement { get; init; }
    public string? District { get; init; }
    public string? City { get; init; }
    public string? CityIbgeCode { get; init; }
    public string? State { get; init; }
}

public sealed class SignUpCompany
{
    public string? Cnpj { get; init; }
    public string? LegalName { get; init; }
    public string? TradeName { get; init; }
    public string? TaxRegime { get; init; }
    public string? StateRegistration { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public SignUpAddress? Address { get; init; }
}

/// <summary>POST /v1/auth/signup: a new company with its owner</summary>
public sealed class SignUpRequest
{
    public SignUpUser? User { get; init; }
    public SignUpCompany? Company { get; init; }

    /// <summary>
    /// The code of the partner who referred the company (?ref= of the site, docs/10 §3.5); an
    /// unknown code is ignored
    /// </summary>
    public string? ReferralCode { get; init; }
}
