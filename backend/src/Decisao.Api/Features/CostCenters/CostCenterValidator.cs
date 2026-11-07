using Decisao.Api.Common.Validation;
using FastEndpoints;

namespace Decisao.Api.Features.CostCenters;

public sealed class CostCenterValidator : Validator<CostCenterRequest>
{
    public CostCenterValidator()
    {
        RuleFor(r => r.Code).MaxLength(50);
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
    }
}
