namespace Decisao.Api.Features.Auth.SwitchTenant;

/// <summary>POST /v1/auth/switch-tenant: the company (CNPJ) to enter</summary>
public sealed class SwitchTenantRequest
{
    public string? TenantId { get; init; }
}
