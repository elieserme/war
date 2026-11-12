using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.ProductCategories;

public sealed class ProductCategoryValidator : Validator<ProductCategoryRequest>
{
    public ProductCategoryValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Slug).MaxLength(255).Pattern("[a-z0-9]+(-[a-z0-9]+)*", "Use letras minúsculas, números e hífens.");
        RuleFor(r => r.Description).MaxLength(5000);
    }
}
