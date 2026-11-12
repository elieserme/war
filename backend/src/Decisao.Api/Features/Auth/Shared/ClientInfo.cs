namespace Decisao.Api.Features.Auth.Shared;

/// <summary>Where a request comes from, kept with its session: the first X-Forwarded-For (or the connection) and the User-Agent</summary>
public sealed record ClientInfo(string? Ip, string? UserAgent)
{
    public static ClientInfo Of(HttpContext context)
    {
        var request = context.Request;
        var ip = request.Headers["X-Forwarded-For"].ToString().Split(',')[0].Trim();
        if (ip.Length == 0)
        {
            ip = context.Connection.RemoteIpAddress?.ToString() ?? "";
        }
        var agent = request.Headers.UserAgent.ToString();
        return new ClientInfo(ip.Length > 0 ? Truncate(ip, 45) : null, agent.Length > 0 ? Truncate(agent, 500) : null);
    }

    private static string Truncate(string s, int n)
    {
        var runes = s.EnumerateRunes().ToArray();
        return runes.Length <= n ? s : string.Concat(runes.Take(n).Select(r => r.ToString()));
    }
}
