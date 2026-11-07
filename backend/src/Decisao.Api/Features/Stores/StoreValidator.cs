using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Stores;

public sealed class StoreValidator : Validator<StoreRequest>
{
    public StoreValidator() => RuleFor(r => r.Name).NotBlank().MaxLength(255);
}
