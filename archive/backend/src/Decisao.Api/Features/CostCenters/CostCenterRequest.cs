using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.CostCenters;

[BodyName("entity")]
public sealed class CostCenterRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Code { get; init; }
    public string? Name { get; init; }
    public bool Active { get; init; } = true;
}
