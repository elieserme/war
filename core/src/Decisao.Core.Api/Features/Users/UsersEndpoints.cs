using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dapper;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public sealed record PermissionItem(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("module")] string Module,
    [property: JsonPropertyName("description")] string Description);

public sealed record RoleRefDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name);

public sealed record MemberUserDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("mfaEnabled")] bool MfaEnabled,
    [property: JsonPropertyName("socialLoginEnabled")] bool SocialLoginEnabled,
    [property: JsonPropertyName("socialProviders")] string[] SocialProviders);

public sealed record MembershipResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("user")] MemberUserDto? User,
    [property: JsonPropertyName("roles")] RoleRefDto[] Roles,
    [property: JsonPropertyName("storeIds")] Guid[] StoreIds,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("isOwner")] bool IsOwner,
    [property: JsonPropertyName("jobTitle")] string? JobTitle,
    [property: JsonPropertyName("commissionPercent")] string CommissionPercent,
    [property: JsonPropertyName("defaultStoreId")] Guid? DefaultStoreId,
    [property: JsonPropertyName("joinedAt")] string JoinedAt);

public static partial class UsersEndpoints
{
    public static readonly ResourceSpec RoleSpec = new()
    {
        Entity = "Role",
        Table = "role",
        Permission = "roles",
        Fields =
        [
            new("code", "code", ColumnKind.Text, NotBlank: true, MaxLength: 50, Pattern: "[a-z0-9_]+", PatternMessage: "Use letras minúsculas, números e _."),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 100),
            new("description", "description", ColumnKind.Text, MaxLength: 500),
            new("isSystem", "is_system", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("permissionCodes", "permission_codes", ColumnKind.TextList, DefaultValue: Array.Empty<string>()),
        ],
        SearchJsonFields = ["code", "name"],
        Hooks = new RoleHooks()
    };

    private sealed class RoleHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null && existing.GetBool("isSystem"))
            {
                if (existing.GetString("code") == PermissionCatalog.OwnerRole)
                    throw ProblemException.Conflict("conflict", "O perfil de proprietário não pode ser alterado.");
                if (!string.Equals(existing.GetString("code"), record.GetString("code"), StringComparison.Ordinal))
                    throw ProblemException.Invalid("code", "O código de um perfil do sistema não pode mudar.");
            }

            var codes = (record.Get("permissionCodes") as string[] ?? []).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (codes.Length > 0)
            {
                var known = new HashSet<string>(StringComparer.Ordinal);
                {
                    var cmd = tx.Sql("select code from public.permission where code = any($1)");
                    await using var r = await cmd.ExecuteReaderAsync([codes], cancellationToken: ct);
                    while (await r.ReadAsync(ct)) known.Add(r.GetString(0));
                }

                var unknown = codes.Where(c => !known.Contains(c)).ToArray();
                if (unknown.Length > 0)
                    throw ProblemException.Invalid("permissionCodes", $"Permissão desconhecida: {string.Join(", ", unknown)}.");

                if (!caller.Access.Owner)
                {
                    foreach (var code in codes)
                    {
                        if (!caller.Can(code))
                            throw ProblemException.Forbidden("forbidden", "Você não pode conceder permissões que não possui.");
                    }
                }
            }
            record.Set("permissionCodes", codes);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetBool("isSystem"))
                throw ProblemException.Conflict("cannot_delete", "Perfis do sistema não podem ser excluídos.");
            return Task.CompletedTask;
        }

    }

    public static void MapUsersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapCrudResource("/v1/roles", RoleSpec, "Roles");

        routes.MapGet("/v1/permissions", ListPermissionsAsync)
            .WithTags("Roles")
            .WithSummary("List permission catalog (Dapper.AOT intercepted)");

        var users = routes.MapGroup("/v1/users").WithTags("Users");
        users.MapGet("", ListMembershipsAsync).WithSummary("List company memberships").Produces<MembershipResponse[]>();
        users.MapGet("/{id:guid}", GetMembershipAsync).WithSummary("Get company membership by id").Produces<MembershipResponse>();
        users.MapGet("/invitations", ListInvitationsAsync)
            .WithSummary("List company invitations").Produces<JsonArray>();
        users.MapPost("/invitations", CreateInvitationAsync)
            .WithSummary("Invite a user to the company by email").Produces<JsonObject>(StatusCodes.Status201Created);
        users.MapDelete("/invitations/{id:guid}", RevokeInvitationAsync)
            .WithSummary("Revoke a company invitation").Produces(StatusCodes.Status204NoContent);
        users.MapPost("/invitations/{id:guid}/resend", ResendInvitationAsync)
            .WithSummary("Resend a pending or expired invitation with a fresh token").Produces<JsonObject>();

        users.MapPut("/{id:guid}", UpdateMemberAsync)
            .WithSummary("Update company membership roles, stores, status, job title, and commission").Produces<MembershipResponse>();
        users.MapGet("/{id:guid}/revisions", GetMemberRevisionsAsync)
            .WithSummary("List audit revisions for a company membership").Produces<JsonArray>();
        users.MapPost("/{id:guid}/reset-mfa", ResetMemberMfaAsync)
            .WithSummary("Disable MFA for a company member (owner only)").Produces<MembershipResponse>();
        users.MapPost("/{id:guid}/enable-social-login", EnableMemberSocialLoginAsync)
            .WithSummary("Re-enable social login for a company member (owner only)").Produces<MembershipResponse>();
        users.MapPost("/{id:guid}/disable-social-login", DisableMemberSocialLoginAsync)
            .WithSummary("Disable social login and unlink providers for a company member (owner only)").Produces<MembershipResponse>();
    }

    [DapperAot]
    private static async Task<IResult> ListPermissionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "roles.read", ct);
        var items = await db.GlobalAsync(async (conn, _) =>
        {
            var rows = await conn.QueryAsync<PermissionItem>(
                "select code as Code, module as Module, description as Description from public.permission order by module, code");
            return rows.ToArray();
        }, ct);

        var groups = new System.Text.Json.Nodes.JsonArray();
        foreach (var grp in items.GroupBy(i => i.Module, StringComparer.Ordinal))
        {
            var perms = new System.Text.Json.Nodes.JsonArray();
            foreach (var p in grp)
            {
                perms.Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                {
                    ["code"] = p.Code,
                    ["description"] = p.Description
                });
            }
            groups.Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["module"] = grp.Key,
                ["permissions"] = perms
            });
        }

        return Results.Json(groups, Infrastructure.Serialization.AppJsonContext.Default.JsonArray);
    }
}
