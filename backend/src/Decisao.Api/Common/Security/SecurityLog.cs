using Decisao.Api.Common.Http;

namespace Decisao.Api.Common.Security;

/// <summary>
/// Leaves in the log (a warning, so with LOG_LEVEL=info too) what an attack on an account looks
/// like: an account locked by wrong passwords, a rotated refresh token used again. The rate limit
/// is at the CDN, so the API is the one place that sees them by account. Ids and the IP only:
/// never the e-mail, the password or a token (docs/01 §7).
/// </summary>
public static class SecurityLog
{
    /// <summary>The log of the API, set as it starts (Program)</summary>
    public static ILogger? Log { get; set; }

    /// <summary>The event of a request: with its id and the IP of the client</summary>
    public static void Event(HttpContext context, string name, string key, object id) =>
        Log?.LogWarning("security: {Event} requestId={RequestId} ip={Ip} {Key}={Id}",
            name, RequestIds.Of(context), ClientIp.Of(context), key, id);

    /// <summary>The event where the request is not at hand</summary>
    public static void Event(string name, string key, object id) =>
        Log?.LogWarning("security: {Event} {Key}={Id}", name, key, id);
}
