using System.Net;

namespace Decisao.Core.Api.Infrastructure.Http;

internal static class ClientAddress
{
    public static string? Read(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        var trusted = ctx.RequestServices.GetRequiredService<IConfiguration>()["CLOUDFLARE_PROXY_IP"];
        if (trusted is not null && IPAddress.TryParse(trusted, out var proxy)
            && remote?.MapToIPv6().Equals(proxy.MapToIPv6()) == true
            && ctx.Request.Headers["CF-Connecting-IP"] is { Count: 1 } values
            && IPAddress.TryParse(values[0], out var client))
            return client.ToString();
        return remote?.ToString();
    }
}
