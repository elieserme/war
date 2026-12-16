using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.FinancialCategories;

/// <summary>The chart of accounts (04 §10): a tree of income and expense categories</summary>
public sealed class FinancialCategoryResource : CrudResource<FinancialCategory, FinancialCategoryRequest, FinancialCategoryResponse>
{
    public override string Route => "/v1/financial-categories";
    public override string Entity => "FinancialCategory";
    public override string Permission => "financial_categories";
    public override IReadOnlyList<string> Search => ["code", "name"];

    protected override IEnumerable<ResourceField<FinancialCategory>> ListFields =>
    [
        ResourceField<FinancialCategory>.Of("parentId", e => e.ParentId),
        ResourceField<FinancialCategory>.Of("code", e => e.Code),
        ResourceField<FinancialCategory>.Of("name", e => e.Name),
        ResourceField<FinancialCategory>.Of("kind", e => e.Kind),
        ResourceField<FinancialCategory>.Of("dreGroup", e => e.DreGroup),
        ResourceField<FinancialCategory>.Of("isSystem", e => e.IsSystem),
        ResourceField<FinancialCategory>.Of("active", e => e.Active),
    ];

    public override FinancialCategoryResponse ToResponse(FinancialCategory e) =>
        new(e.Id, e.ParentId, e.Code, e.Name, e.Kind, e.DreGroup, e.IsSystem, e.Active);

    public override void Apply(FinancialCategoryRequest r, FinancialCategory e, CrudContext context)
    {
        e.ParentId = r.ParentId;
        e.Code = r.Code;
        e.Name = r.Name!;
        e.Kind = r.Kind!;
        e.DreGroup = r.DreGroup;
        e.Active = r.Active;
    }

    /// <summary>The parent has the same kind; a category is never under itself; isSystem is kept</summary>
    public override async Task Validate(CrudContext context, FinancialCategory record, FinancialCategory? existing)
    {
        record.IsSystem = existing?.IsSystem ?? false;
        if (record.ParentId is not { } parent)
        {
            return;
        }
        var parents = (await context.Sql.Rows($"select id, parent_id, kind from financial_category where tenant_id = {context.Sql.TenantId}",
            r => (Id: r.GetGuid(0), ParentId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Kind: r.GetString(2)))).ToDictionary(c => c.Id);
        if (!parents.TryGetValue(parent, out var found))
        {
            throw Problem.Invalid("parentId", "Categoria pai não encontrada.").ToException();
        }
        if (found.Kind != record.Kind)
        {
            throw Problem.Invalid("parentId", "A categoria pai deve ser do mesmo tipo.").ToException();
        }
        var seen = new HashSet<Guid>();
        for (Guid? each = parent; each is { } id && seen.Add(id);)
        {
            if (id == record.Id)
            {
                throw Problem.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.").ToException();
            }
            each = parents.TryGetValue(id, out var row) ? row.ParentId : null;
        }
    }

    public override Task BeforeDelete(CrudContext context, FinancialCategory record) => record.IsSystem
        ? throw Problem.Conflict("system_record", "As categorias padrão não podem ser excluídas.").ToException()
        : Task.CompletedTask;

    public static List<FinancialCategoryNode> Tree(IReadOnlyList<FinancialCategoryResponse> list)
    {
        var known = list.Select(c => c.Id).ToHashSet();
        List<FinancialCategoryNode> Under(Guid? parent) => list
            .Where(c => parent is null ? c.ParentId is not { } p || !known.Contains(p) : c.ParentId == parent)
            .Select(c => new FinancialCategoryNode(c, Under(c.Id))).ToList();
        return Under(null);
    }
}
