using Decisao.Api.Common;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Users.Invitations;

/// <summary>An invitation of the company; a pending one past its expiry reads as expired</summary>
public sealed record InvitationResponse(Guid Id, string Email, string? Name, IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<Guid> StoreIds, string Status, DateTime ExpiresAt, DateTime CreatedAt, DateTime? AcceptedAt)
{
    public static string StatusOf(Invitation i) =>
        i.Status == "pending" && i.ExpiresAt <= Clock.Now() ? "expired" : i.Status;

    public static InvitationResponse Of(Invitation i) =>
        new(i.Id, i.Email, i.Name, i.RoleIds, i.StoreIds, StatusOf(i), i.ExpiresAt, i.CreatedAt, i.AcceptedAt);
}
