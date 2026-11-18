using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.PasswordFlows;

public sealed class ChangePasswordValidator : Validator<ChangePasswordRequest>
{
    public ChangePasswordValidator()
    {
        RuleFor(r => r.CurrentPassword).Required();
        RuleFor(r => r.NewPassword).Required();
    }
}

public sealed class RecoverPasswordValidator : Validator<RecoverPasswordRequest>
{
    public RecoverPasswordValidator() => RuleFor(r => r.Email).NotBlank().Email();
}

public sealed class ResetPasswordValidator : Validator<ResetPasswordRequest>
{
    public ResetPasswordValidator()
    {
        RuleFor(r => r.Token).NotBlank();
        RuleFor(r => r.NewPassword).Required();
    }
}
