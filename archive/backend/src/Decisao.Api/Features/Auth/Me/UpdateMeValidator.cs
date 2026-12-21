using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.Me;

public sealed class UpdateMeValidator : Validator<UpdateMeRequest>
{
    public UpdateMeValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Phone).MaxLength(30);
        RuleFor(r => r.Locale).MaxLength(10);
    }
}
