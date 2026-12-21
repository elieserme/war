using Decisao.Api.Common.Validation;
using FastEndpoints;

namespace Decisao.Api.Features.FinancialCategories;

public sealed class FinancialCategoryValidator : Validator<FinancialCategoryRequest>
{
    public FinancialCategoryValidator()
    {
        RuleFor(r => r.Code).MaxLength(50);
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Kind).Required().Pattern("income|expense");
        RuleFor(r => r.DreGroup)
            .Pattern("gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other");
    }
}
