using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Common.Http;

/// <summary>
/// With API_DOMAIN, a request whose Host is none of the domains is refused with 403
/// forbidden_host, before CORS and the routes (docs/02-api.md §3). Case, port and the final
/// dot are ignored; subdomains do not pass. The health checks stay open: the healthcheck of
/// the container calls localhost.
/// </summary>
public static class HostCheck
{
    public static IApplicationBuilder UseHostCheck(this IApplicationBuilder app, AppSettings settings)
    {
        if (settings.ApiDomains.Count == 0)
        {
            return app;
        }
        var allowed = settings.ApiDomains.ToHashSet(StringComparer.Ordinal);
        return app.Use((context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            if (path == "/health" || path.StartsWith("/health/", StringComparison.Ordinal))
            {
                return next(context);
            }
            var host = context.Request.Host.Host.ToLowerInvariant().TrimEnd('.');
            return allowed.Contains(host)
                ? next(context)
                : ProblemWriter.WriteAsync(context, Problem.Forbidden("forbidden_host", "Domínio não permitido."));
        });
    }
}
