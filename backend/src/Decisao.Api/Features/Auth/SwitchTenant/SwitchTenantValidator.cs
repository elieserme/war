using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.SwitchTenant;

public sealed class SwitchTenantValidator : Validator<SwitchTenantRequest>
{
    public SwitchTenantValidator() => RuleFor(r => r.TenantId).NotBlank();
}
