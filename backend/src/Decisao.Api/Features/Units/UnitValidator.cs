using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Units;

public sealed class UnitValidator : Validator<UnitRequest>
{
    public UnitValidator()
    {
        RuleFor(r => r.Code).NotBlank().MaxLength(10);
        RuleFor(r => r.Description).NotBlank().MaxLength(255);
        RuleFor(r => (short?)r.Decimals).AtLeast((short)0).AtMost((short)4).OverridePropertyName("decimals");
    }
}
