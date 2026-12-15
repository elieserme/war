using System.Net;

namespace Decisao.Api.Common.Http;

/// <summary>
/// The address of whoever made the request, as the sessions and the audit show it.
///
/// It is CF-Connecting-IP when it is a valid IP: Cloudflare, the only way to the API in
/// production (its ranges alone pass the firewall, with Authenticated Origin Pulls), sets it to
/// the address that connected to it, replacing one the client sent. Without it (dev, the tests)
/// the peer of the connection. X-Forwarded-For is not read: a client writes what it wants there.
/// </summary>
public static class ClientIp
{
    public static string Of(HttpContext context)
    {
        if (IPAddress.TryParse(context.Request.Headers["CF-Connecting-IP"].ToString().Trim(), out var client))
        {
            return Text(client);
        }
        return context.Connection.RemoteIpAddress is { } remote
            && !remote.Equals(IPAddress.Any) && !remote.Equals(IPAddress.IPv6Any) ? Text(remote) : "";
    }

    private static string Text(IPAddress ip) => (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
}
