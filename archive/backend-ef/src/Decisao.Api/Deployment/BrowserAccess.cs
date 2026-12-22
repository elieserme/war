using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Decisao.Api.Deployment;

internal static class BrowserAccess
{
    internal static bool AddBrowserCors(this WebApplicationBuilder builder)
    {
        var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>()?
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray() ?? [];
        foreach (var origin in origins)
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || origin != uri.GetLeftPart(UriPartial.Authority) ||
                uri.UserInfo.Length != 0 || (uri.Scheme != "https" && !(uri.IsLoopback && uri.Scheme == "http")))
                throw new InvalidOperationException("Invalid browser origin. Use HTTPS without a trailing slash.");
        if (origins.Length == 0) return false;
        builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy.WithOrigins(origins)
            .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("X-Total-Count", "Content-Disposition", "X-Request-Id")));
        return true;
    }

    internal static void UseConfiguredProxy(this WebApplication app)
    {
        if (app.Configuration["Proxy:Address"] is { Length: > 0 } address)
        {
            var proxy = IPAddress.Parse(address);
            var options = new ForwardedHeadersOptions {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            };
            options.KnownProxies.Add(proxy);
            app.UseForwardedHeaders(options);
        }
    }
}
