using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Users.Members;

public sealed class UpdateMemberValidator : Validator<UpdateMemberRequest>
{
    public UpdateMemberValidator()
    {
        RuleFor(r => r.RoleIds).Required();
        RuleFor(r => r.Status).Pattern("active|suspended");
        RuleFor(r => r.JobTitle).MaxLength(255);
        RuleFor(r => r.CommissionPercent).AtLeast(0m).AtMost(100m);
    }
}
