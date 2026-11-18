using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Users.Invitations;

public sealed class InviteValidator : Validator<InviteRequest>
{
    public InviteValidator()
    {
        RuleFor(r => r.Email).NotBlank().Email().MaxLength(255);
        RuleFor(r => r.Name).MaxLength(255);
        RuleFor(r => r.RoleIds).Must(r => r is { Count: > 0 }).WithMessage(RuleExtensions.EmptyMessage);
    }
}
