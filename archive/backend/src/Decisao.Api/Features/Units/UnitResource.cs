using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Units;

/// <summary>The units of measure of the products (03 §5)</summary>
public sealed class UnitResource : CrudResource<Unit, UnitRequest, UnitResponse>
{
    public override string Route => "/v1/units";
    public override string Entity => "Unit";
    public override string Permission => "units";
    public override IReadOnlyList<string> Search => ["code", "description"];

    protected override IEnumerable<ResourceField<Unit>> ListFields =>
    [
        ResourceField<Unit>.Of("code", e => e.Code),
        ResourceField<Unit>.Of("description", e => e.Description),
        ResourceField<Unit>.Of("decimals", e => e.Decimals),
    ];

    public override UnitResponse ToResponse(Unit e) => new(e.Id, e.Code, e.Description, e.Decimals);

    public override void Apply(UnitRequest r, Unit e, CrudContext context)
    {
        e.Code = r.Code!;
        e.Description = r.Description!;
        e.Decimals = r.Decimals;
    }
}
