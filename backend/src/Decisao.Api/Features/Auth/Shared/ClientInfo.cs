namespace Decisao.Api.Features.Auth.Shared;

/// <summary>
/// Where a request comes from, kept with its session and shown in the list of sessions: the IP
/// of ClientIp (CF-Connecting-IP behind Cloudflare) and the User-Agent
/// </summary>
public sealed record ClientInfo(string? Ip, string? UserAgent)
{
    public static ClientInfo Of(HttpContext context)
    {
        var ip = Common.Http.ClientIp.Of(context);
        var agent = context.Request.Headers.UserAgent.ToString();
        return new ClientInfo(ip.Length > 0 ? ip : null, agent.Length > 0 ? Truncate(agent, 500) : null);
    }

    private static string Truncate(string s, int n)
    {
        var runes = s.EnumerateRunes().ToArray();
        return runes.Length <= n ? s : string.Concat(runes.Take(n).Select(r => r.ToString()));
    }
}
