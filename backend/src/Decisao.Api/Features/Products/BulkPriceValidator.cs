using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Products;

public sealed class BulkPriceValidator : Validator<BulkPriceRequest>
{
    public BulkPriceValidator()
    {
        RuleFor(r => r.Mode).Required().Pattern("percent|fixed");
        RuleFor(r => r.Value).Required();
    }
}
