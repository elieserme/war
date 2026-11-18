using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Colors;

public sealed class ColorValidator : Validator<ColorRequest>
{
    public ColorValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Rgb).Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})");
    }
}
