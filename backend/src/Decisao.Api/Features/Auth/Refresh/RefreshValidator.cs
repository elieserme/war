using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.Refresh;

public sealed class RefreshValidator : Validator<RefreshRequest>
{
    public RefreshValidator() => RuleFor(r => r.RefreshToken).NotBlank();
}
