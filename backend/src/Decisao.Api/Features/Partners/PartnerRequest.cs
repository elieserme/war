using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Features.Partners;

/// <summary>Documents and CEPs: digits (and the letters of the CNPJ), blank as null</summary>
internal static class Texts
{
    public static string? Digits(string? value) => string.IsNullOrWhiteSpace(value) ? null : Cnpj.Normalize(value);

    public static string? Email(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

public sealed class PartnerAddressRequest : IChildRequest
{
    private readonly string kind = "main";
    private readonly string? zipCode;
    private readonly string? state;
    private readonly string country = "BR";

    public Guid? Id { get; init; }

    /// <summary>main, billing, shipping or other</summary>
    public string? Kind { get => kind; init => kind = value ?? "main"; }

    public string? ZipCode { get => zipCode; init => zipCode = Texts.Digits(value); }
    public string? Street { get; init; }
    public string? Number { get; init; }
    public string? Complement { get; init; }
    public string? District { get; init; }
    public string? City { get; init; }
    public string? CityIbgeCode { get; init; }
    public string? State { get => state; init => state = value?.Trim().ToUpperInvariant(); }
    public string? Country { get => country; init => country = value ?? "BR"; }
    public bool IsDefault { get; init; }
}

public sealed class PartnerContactRequest : IChildRequest
{
    private readonly string? email;

    public Guid? Id { get; init; }
    public string? Name { get; init; }
    public string? Role { get; init; }
    public string? Email { get => email; init => email = Texts.Email(value); }
    public string? Phone { get; init; }
    public string? Notes { get; init; }
}

/// <summary>A customer and/or supplier, person (CPF) or company (CNPJ), with addresses and contacts (03 §4)</summary>
[BodyName("entity")]
public sealed class PartnerRequest : IHasId
{
    private readonly string? document;
    private readonly string? email;
    private readonly string ieIndicator = "non_contributor";

    public Guid? Id { get; init; }
    public string? Code { get; init; }

    /// <summary>individual = PF (CPF), company = PJ (CNPJ)</summary>
    public string? PersonType { get; init; }

    /// <summary>Optional, unique, kept without punctuation</summary>
    public string? Document { get => document; init => document = Texts.Digits(value); }

    /// <summary>Name or legal name</summary>
    public string? Name { get; init; }

    public string? TradeName { get; init; }
    public string? StateRegistration { get; init; }
    public string? IeIndicator { get => ieIndicator; init => ieIndicator = value ?? "non_contributor"; }
    public string? MunicipalRegistration { get; init; }
    public DateOnly? BirthDate { get; init; }
    public string? Email { get => email; init => email = Texts.Email(value); }
    public string? Phone { get; init; }
    public string? Mobile { get; init; }
    public string? Whatsapp { get; init; }
    public bool IsCustomer { get; init; } = true;
    public bool IsSupplier { get; init; }
    public decimal CreditLimit { get; init; }
    public Guid? DefaultPaymentTermId { get; init; }
    public string? Notes { get; init; }
    public List<string>? Tags { get; init; }
    public bool Active { get; init; } = true;
    public List<PartnerAddressRequest>? Addresses { get; init; }
    public List<PartnerContactRequest>? Contacts { get; init; }
}
