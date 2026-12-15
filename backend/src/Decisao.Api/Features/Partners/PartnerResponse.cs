using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.Partners;

public sealed record PartnerAddressResponse(Guid Id, string Kind, string? ZipCode, string Street, string? Number,
    string? Complement, string? District, string City, string? CityIbgeCode, string State, string Country, bool IsDefault);

public sealed record PartnerContactResponse(Guid Id, string Name, string? Role, string? Email, string? Phone, string? Notes);

public sealed record PartnerResponse(
    Guid Id,
    string? Code,
    string PersonType,
    string? Document,
    string Name,
    string? TradeName,
    string? StateRegistration,
    string IeIndicator,
    string? MunicipalRegistration,
    DateOnly? BirthDate,
    string? Email,
    string? Phone,
    string? Mobile,
    string? Whatsapp,
    bool IsCustomer,
    bool IsSupplier,
    [property: Scale(2)] decimal CreditLimit,
    Guid? DefaultPaymentTermId,
    string? Notes,
    IReadOnlyList<string> Tags,
    bool Active,
    IReadOnlyList<PartnerAddressResponse> Addresses,
    IReadOnlyList<PartnerContactResponse> Contacts);

/// <summary>What the company did with the partner (04 §5)</summary>
public sealed record PartnerSummaryResponse(
    Guid PartnerId,
    [property: Scale(2)] decimal TotalSold,
    long SalesCount,
    DateTime? LastSaleAt,
    [property: Scale(2)] decimal TotalPurchased,
    long ReceiptsCount,
    [property: Scale(2)] decimal OpenReceivable,
    [property: Scale(2)] decimal OverdueReceivable,
    [property: Scale(2)] decimal OpenPayable,
    long OpenServiceOrders);
