using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Features.Stores;

[BodyName("entity")]
public sealed class StoreRequest : IHasId
{
    private readonly string? name;
    private readonly string? cnpj;
    private readonly string? email;
    private readonly string? zipCode;
    private readonly string? state;

    public Guid? Id { get; init; }

    /// <summary>The photo of the deleted record, set by a restore (the files are kept)</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RestoredImagePath { get; set; }

    public string? Name { get => name; init => name = value?.ToUpperInvariant(); }

    /// <summary>Optional; kept without punctuation (blank is none)</summary>
    public string? Cnpj { get => cnpj; init => cnpj = string.IsNullOrWhiteSpace(value) ? null : Common.Validation.Cnpj.Normalize(value); }

    /// <summary>Free text printed on the service orders and the quotes, e.g. "Seg a sex 8h às 18h"</summary>
    public string? OpeningHours { get; init; }

    public string? StateRegistration { get; init; }
    public string? Email { get => email; init => email = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant(); }
    public string? Phone { get; init; }

    /// <summary>The address of the store, printed on its documents instead of the company's; the CEP kept as digits</summary>
    public string? ZipCode { get => zipCode; init => zipCode = string.IsNullOrWhiteSpace(value) ? null : Common.Validation.Cnpj.OnlyDigits(value); }

    public string? Street { get; init; }
    public string? Number { get; init; }
    public string? Complement { get; init; }
    public string? District { get; init; }
    public string? City { get; init; }
    public string? CityIbgeCode { get; init; }
    public string? State { get => state; init => state = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant(); }

    /// <summary>
    /// One per company at most: marking a store takes the mark off the other. A PUT without the
    /// mark (a client older than it) keeps it.
    /// </summary>
    public bool? IsHeadquarters { get; init; }
}
