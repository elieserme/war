using System.Text.RegularExpressions;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;

namespace Decisao.Api.Features.Roles;

/// <summary>
/// The roles of the company (04 §2): a code, a name and permission codes of the catalog. The
/// system roles of the seed keep their code and cannot be deleted; owner cannot be changed.
/// </summary>
public sealed partial class RoleResource : CrudResource<Role, RoleRequest, RoleResponse>
{
    private static readonly HashSet<string> Known = Catalog.Permissions.Select(p => p.Code).ToHashSet(StringComparer.Ordinal);

    public override string Route => "/v1/roles";
    public override string Entity => "Role";
    public override string Permission => "roles";
    public override string? TrashPermission => "roles.delete";
    public override IReadOnlyList<string> Search => ["code", "name"];

    protected override IEnumerable<ResourceField<Role>> ListFields =>
    [
        ResourceField<Role>.Of("code", e => e.Code),
        ResourceField<Role>.Of("name", e => e.Name),
        ResourceField<Role>.Of("description", e => e.Description),
        ResourceField<Role>.Of("isSystem", e => e.IsSystem),
    ];

    public override RoleResponse ToResponse(Role e) => new(e.Id, e.Code, e.Name, e.Description, e.IsSystem, e.PermissionCodes);

    public override void Apply(RoleRequest r, Role e, CrudContext context)
    {
        e.Code = r.Code ?? "";
        e.Name = r.Name ?? "";
        e.Description = r.Description;
        e.PermissionCodes = r.PermissionCodes ?? [];
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{1,49}$")]
    private static partial Regex CodeShape();

    public override Task Validate(CrudContext context, Role record, Role? existing)
    {
        if (existing is not null)
        {
            if (existing.Code == Access.OwnerRole)
            {
                throw Problem.Conflict("conflict", "O perfil owner não pode ser alterado.").ToException();
            }
            if (existing.IsSystem && existing.Code != record.Code)
            {
                throw Problem.Invalid("code", "O código de um perfil de sistema não pode ser alterado.").ToException();
            }
            // Who is not an owner changes only a role they hold whole
            if (!context.Caller.Access.Owner && existing.PermissionCodes.Any(c => !context.Caller.Can(c)))
            {
                throw Problem.Forbidden("forbidden", "Você não pode alterar um perfil com permissões que não possui.").ToException();
            }
        }
        if (!CodeShape().IsMatch(record.Code))
        {
            throw Problem.Invalid("code", "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.").ToException();
        }
        if (string.IsNullOrWhiteSpace(record.Name))
        {
            throw Problem.Invalid("name", "Informe o nome.").ToException();
        }
        var codes = record.PermissionCodes.Distinct().Order(StringComparer.Ordinal).ToList();
        var unknown = codes.Where(c => !Known.Contains(c)).ToList();
        if (unknown.Count > 0)
        {
            throw Problem.Invalid("permissionCodes", "Permissões desconhecidas: " + string.Join(", ", unknown)).ToException();
        }
        if (!context.Caller.Access.Owner && codes.Any(c => !context.Caller.Can(c)))
        {
            throw Problem.Forbidden("forbidden", "Você não pode atribuir permissões que não possui.").ToException();
        }
        record.PermissionCodes = codes;
        return Task.CompletedTask;
    }

    public override Task BeforeDelete(CrudContext context, Role record) => record.IsSystem
        ? throw Problem.Conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.").ToException()
        : Task.CompletedTask;

    public override void AfterWrite(IServiceProvider services) => services.GetRequiredService<AccessCache>().Invalidate();
}
