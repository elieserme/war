using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Auth.Invitations;

/// <summary>
/// POST /v1/auth/invitations/{token}/accept: without an account, the name and password of
/// the new one; with an account, its password (unless signed in as that user)
/// </summary>
[OptionalBody]
public sealed class AcceptInvitationRequest
{
    public string? Name { get; init; }
    public string? Password { get; init; }
}
