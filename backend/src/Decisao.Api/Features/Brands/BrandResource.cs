using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Brands;

/// <summary>The brands with their models (03 §5)</summary>
public sealed class BrandResource : CrudResource<Brand, BrandRequest, BrandResponse>
{
    public override string Route => "/v1/brands";
    public override string Entity => "Brand";
    public override string Permission => "brands";

    protected override IEnumerable<ResourceField<Brand>> ListFields => [ResourceField<Brand>.Of("name", e => e.Name)];

    public override IQueryable<Brand> Query(AppDbContext db) => db.Brands.Include(b => b.Models.OrderBy(m => m.Id));

    public override async Task Load(Sql sql, IReadOnlyList<Brand> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Models, nameof(BrandModel.BrandId), c => c.BrandId, "t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, Brand record, Brand? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Models, record.Models, c => c.BrandId = record.Id, ct);
    }


    public override BrandResponse ToResponse(Brand e) =>
        new(e.Id, e.Name, e.Models.OrderBy(m => m.Id).Select(m => new BrandModelResponse(m.Id, m.Name)).ToList());

    public override void Apply(BrandRequest r, Brand e, CrudContext context)
    {
        e.Name = r.Name!;
        Children.Replace(e.Models, r.Models, (row, model) => model.Name = row.Name!);
    }
}
