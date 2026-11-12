using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Roles;

public sealed class RoleValidator : Validator<RoleRequest>
{
    public RoleValidator()
    {
        RuleFor(r => r.Name).MaxLength(255);
        RuleFor(r => r.Description).MaxLength(1000);
    }
}
