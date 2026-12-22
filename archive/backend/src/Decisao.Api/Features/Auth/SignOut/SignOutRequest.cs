using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Auth.SignOut;

/// <summary>POST /v1/auth/signout: the session of the token, of a refresh token, or every one</summary>
[OptionalBody]
public sealed class SignOutRequest
{
    public string? RefreshToken { get; init; }
    public bool? AllDevices { get; init; }
}
