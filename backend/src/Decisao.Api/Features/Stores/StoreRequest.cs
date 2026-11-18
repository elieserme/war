using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Features.Stores;

[BodyName("entity")]
public sealed class StoreRequest : IHasId
{
    private readonly string? name;
    private readonly string? cnpj;

    public Guid? Id { get; init; }

    public string? Name { get => name; init => name = value?.ToUpperInvariant(); }

    /// <summary>Optional; kept without punctuation (blank is none)</summary>
    public string? Cnpj { get => cnpj; init => cnpj = string.IsNullOrWhiteSpace(value) ? null : Common.Validation.Cnpj.Normalize(value); }
}
