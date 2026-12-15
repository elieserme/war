using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.CostCenters;

/// <summary>The cost centers the titles and entries are split by (04 §10)</summary>
public sealed class CostCenterResource : CrudResource<CostCenter, CostCenterRequest, CostCenterResponse>
{
    public override string Route => "/v1/cost-centers";
    public override string Entity => "CostCenter";
    public override string Permission => "cost_centers";
    public override IReadOnlyList<string> Search => ["code", "name"];

    protected override IEnumerable<ResourceField<CostCenter>> ListFields =>
    [
        ResourceField<CostCenter>.Of("code", e => e.Code),
        ResourceField<CostCenter>.Of("name", e => e.Name),
        ResourceField<CostCenter>.Of("active", e => e.Active),
    ];

    public override CostCenterResponse ToResponse(CostCenter e) => new(e.Id, e.Code, e.Name, e.Active);

    public override void Apply(CostCenterRequest r, CostCenter e, CrudContext context)
    {
        e.Code = r.Code;
        e.Name = r.Name!;
        e.Active = r.Active;
    }
}
