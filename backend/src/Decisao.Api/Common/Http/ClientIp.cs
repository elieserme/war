namespace Decisao.Api.Common.Http;

/// <summary>
/// The address of whoever made the request, as the sessions and the audit show it.
///
/// It is CF-Connecting-IP, which Cloudflare (in front of the API in production) sets to the
/// address that connected to it, replacing one the client sent. Without it (no Cloudflare: dev,
/// another proxy), the first of X-Forwarded-For, else the peer's (the connection alone is the
/// edge of Cloudflare). X-Forwarded-For comes after: Cloudflare keeps the one a client sends and
/// appends to it, so its first entry can be forged. Even CF-Connecting-IP is forged by a client
/// that reaches the server around Cloudflare, so the IP stays informative: nothing is decided on it.
/// </summary>
public static class ClientIp
{
    public static string Of(HttpContext context)
    {
        var headers = context.Request.Headers;
        var ip = headers["CF-Connecting-IP"].ToString().Trim();
        var forwarded = headers["X-Forwarded-For"].ToString();
        if (ip.Length == 0 && forwarded.Length > 0)
        {
            ip = forwarded.Split(',')[0].Trim();
        }
        if (ip.Length == 0 && context.Connection.RemoteIpAddress is { } remote
            && !remote.Equals(System.Net.IPAddress.Any) && !remote.Equals(System.Net.IPAddress.IPv6Any))
        {
            ip = (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
        }
        return ip.Length > 45 ? ip[..45] : ip;
    }
}
