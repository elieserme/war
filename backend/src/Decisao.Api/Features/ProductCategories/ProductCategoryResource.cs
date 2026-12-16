using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Storage;

namespace Decisao.Api.Features.ProductCategories;

public sealed class ProductCategoryResource : CrudResource<ProductCategory, ProductCategoryRequest, ProductCategoryResponse>
{
    /// <summary>03 §5: at most 3 levels</summary>
    public const int MaxDepth = 3;

    public override string Route => "/v1/product-categories";
    public override string Entity => "ProductCategory";
    public override string Permission => "categories";
    public override IReadOnlyList<string> Search => ["name", "slug"];

    protected override IEnumerable<ResourceField<ProductCategory>> ListFields =>
    [
        ResourceField<ProductCategory>.Of("parentId", e => e.ParentId),
        ResourceField<ProductCategory>.Of("name", e => e.Name),
        ResourceField<ProductCategory>.Of("slug", e => e.Slug),
        ResourceField<ProductCategory>.Of("description", e => e.Description),
        ResourceField<ProductCategory>.Of("sortOrder", e => e.SortOrder),
        ResourceField<ProductCategory>.Of("active", e => e.Active),
    ];

    public override ProductCategoryResponse ToResponse(ProductCategory e) => View(Snap(e));

    private static ProductCategorySnapshot Snap(ProductCategory e) =>
        new(e.Id, e.ParentId, e.Name, e.Slug, e.Description, e.ImagePath, e.SortOrder, e.Active);

    private static ProductCategoryResponse View(ProductCategorySnapshot s) => new(s.Id, s.ParentId, s.Name, s.Slug, s.Description,
        s.SortOrder, s.Active, ImageUrls.Current?.Url(s.ImagePath), ImageUrls.Current?.ThumbnailUrl(s.ImagePath));

    public override object Snapshot(ProductCategory e) => Snap(e);

    public override object FromHistory(JsonNode data) => View(data.Deserialize(JsonConventions.Info<ProductCategorySnapshot>())!);

    public override ProductCategoryRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<ProductCategoryRequest>())!;
        request.RestoredImagePath = (string?)data["imagePath"];
        return request;
    }

    public override void Apply(ProductCategoryRequest r, ProductCategory e, CrudContext context)
    {
        if (r.RestoredImagePath is { } image)
        {
            e.ImagePath = image;
        }
        e.ParentId = r.ParentId;
        e.Name = r.Name!;
        e.Slug = r.Slug ?? Slugs.Of(r.Name!);
        e.Description = r.Description;
        e.SortOrder = r.SortOrder;
        e.Active = r.Active;
    }

    /// <summary>The parent exists, is not the category or one below it, and the tree keeps at most 3 levels</summary>
    public override async Task Validate(CrudContext context, ProductCategory record, ProductCategory? existing)
    {
        if (record.ParentId is not { } parent)
        {
            return;
        }
        var parents = (await context.Sql.Rows($"select id, parent_id from product_category where tenant_id = {context.Sql.TenantId}",
            r => (Id: r.GetGuid(0), ParentId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)))).ToDictionary(c => c.Id, c => c.ParentId);
        if (!parents.ContainsKey(parent))
        {
            throw Problem.Invalid("parentId", "Categoria pai não encontrada.").ToException();
        }
        // The levels below the category count too when it moves
        var below = existing is null ? 0 : Height(parents, record.Id) - 1;
        var limit = Math.Max(MaxDepth - below, 0);
        var depth = 1;
        for (Guid? each = parent; each is { } current;)
        {
            if (current == record.Id)
            {
                throw Problem.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.").ToException();
            }
            depth++;
            if (depth > limit)
            {
                throw Problem.Invalid("parentId", $"Máximo de {limit} níveis.").ToException();
            }
            each = parents.GetValueOrDefault(current);
        }
    }

    /// <summary>The ids of the category and of every category below it</summary>
    public static async Task<HashSet<Guid>> Subtree(Infrastructure.Persistence.AppDbContext db, Guid category)
    {
        var parents = await db.Sql.Rows($"select id, parent_id from product_category where tenant_id = {db.CurrentTenantId}",
            r => (Id: r.GetGuid(0), ParentId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)));
        var tree = new HashSet<Guid> { category };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var c in parents)
            {
                if (c.ParentId is { } p && tree.Contains(p) && tree.Add(c.Id))
                {
                    grew = true;
                }
            }
        }
        return tree;
    }

    /// <summary>The levels of the subtree of a category (1 = no children)</summary>
    private static int Height<TParents>(TParents parents, Guid id) where TParents : IReadOnlyDictionary<Guid, Guid?>
    {
        var children = parents.Where(p => p.Value == id && p.Key != id).Select(p => p.Key).ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => Height(parents, c)));
    }

    /// <summary>The categories as {data, children}, by sortOrder and name; an unknown parent makes a root</summary>
    public static List<CategoryNode> Tree(IReadOnlyList<ProductCategoryResponse> list)
    {
        var known = list.Select(c => c.Id).ToHashSet();
        List<CategoryNode> Under(Guid? parent) => list
            .Where(c => parent is null ? c.ParentId is not { } p || !known.Contains(p) : c.ParentId == parent)
            .Select(c => new CategoryNode(c, Under(c.Id))).ToList();
        return Under(null);
    }
}
