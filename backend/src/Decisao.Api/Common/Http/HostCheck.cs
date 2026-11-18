using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Common.Http;

/// <summary>
/// Refuses with 403 forbidden_host a request whose Host is none of the domains (API_DOMAIN), so
/// the API answers only by its own name, not by the IP of the server nor a name pointed at it by
/// someone else. The health checks are open: the healthcheck of the container calls localhost.
/// Used only when API_DOMAIN names a domain (Program).
/// </summary>
public sealed class HostCheck(RequestDelegate next, AppSettings settings)
{
    private readonly HashSet<string> allowed = new(settings.ApiDomains, StringComparer.Ordinal);

    public Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        if (path == "/health" || path.StartsWith("/health/", StringComparison.Ordinal))
        {
            return next(context);
        }
        // HostString.Host is without the port (and unbracketed for IPv6)
        var host = context.Request.Host.Host.ToLowerInvariant().TrimEnd('.');
        if (!allowed.Contains(host))
        {
            throw Problem.Forbidden("forbidden_host", "Domínio não permitido.").ToException();
        }
        return next(context);
    }
}
