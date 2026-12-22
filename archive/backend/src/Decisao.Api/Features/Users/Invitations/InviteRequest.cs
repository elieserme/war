namespace Decisao.Api.Features.Users.Invitations;

/// <summary>POST /v1/users/invitations: who to invite, with which roles and stores</summary>
public sealed class InviteRequest
{
    public string? Email { get; init; }
    public string? Name { get; init; }
    public List<Guid>? RoleIds { get; init; }
    public List<Guid>? StoreIds { get; init; }
}
