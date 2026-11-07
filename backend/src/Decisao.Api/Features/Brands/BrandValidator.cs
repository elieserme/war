using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Brands;

public sealed class BrandValidator : Validator<BrandRequest>
{
    public BrandValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleForEach(r => r.Models).ChildRules(model => model.RuleFor(m => m.Name).NotBlank().MaxLength(255));
    }
}
