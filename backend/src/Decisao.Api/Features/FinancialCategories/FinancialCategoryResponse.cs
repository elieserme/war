namespace Decisao.Api.Features.FinancialCategories;

/// <summary>isSystem: a category of the seed of the company (02 §11), which is not deleted</summary>
public sealed record FinancialCategoryResponse(Guid Id, Guid? ParentId, string? Code, string Name, string Kind, string? DreGroup,
    bool IsSystem, bool Active);

public sealed record FinancialCategoryNode(FinancialCategoryResponse Data, IReadOnlyList<FinancialCategoryNode> Children);
