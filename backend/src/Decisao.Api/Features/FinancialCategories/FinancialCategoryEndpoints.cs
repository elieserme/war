using Decisao.Api.Common.Crud;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.FinancialCategories;

public sealed class ListFinancialCategories : ListEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class ExportFinancialCategories : ExportEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class CountFinancialCategories : CountEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class FinancialCategoryTrash : TrashEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class GetFinancialCategory : GetEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class CreateFinancialCategory : CreateEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class PutFinancialCategory : PutEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class DeleteFinancialCategory : DeleteEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class FinancialCategoryRevisions : RevisionsEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;
public sealed class RestoreFinancialCategory : RestoreEndpoint<FinancialCategoryResource, FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>;

/// <summary>GET /v1/financial-categories/tree: every category, as a tree ordered by code and name</summary>
public sealed class FinancialCategoryTree(Infrastructure.Persistence.AppDbContext db) : EndpointWithoutRequest<List<FinancialCategoryNode>>
{
    private static readonly FinancialCategoryResource Resource = new();

    public override void Configure()
    {
        Get("/v1/financial-categories/tree");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller(Resource.Action("read"));
        var rows = await (
            db.FinancialCategories.AsNoTracking().OrderBy(c => c.Code == null).ThenBy(c => c.Code).ThenBy(c => c.Name).ThenBy(c => c.Id)).ToListAsync(ct);
        await Send.OkAsync(FinancialCategoryResource.Tree(rows.Select(Resource.ToResponse).ToList()), ct);
    }
}
