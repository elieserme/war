using System.Text.RegularExpressions;

namespace Decisao.Api.Common.Http;

/// <summary>
/// Every request has an id (docs/02-api.md §3): the client's X-Request-Id when it is a safe
/// token, otherwise a new UUID, answered in the X-Request-Id header and in every problem
/// </summary>
public static partial class RequestIds
{
    private const string Key = "requestId";

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex Safe();

    public static string Of(HttpContext context) =>
        context.Items.TryGetValue(Key, out var id) && id is string s ? s : "";

    /// <summary>Sets the header again after a Clear() of the response</summary>
    public static void Echo(HttpContext context) => context.Response.Headers["X-Request-Id"] = Of(context);

    public static IApplicationBuilder UseRequestIds(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var id = context.Request.Headers["X-Request-Id"].ToString();
        if (!Safe().IsMatch(id))
        {
            id = Guid.NewGuid().ToString();
        }
        context.Items[Key] = id;
        context.Response.Headers["X-Request-Id"] = id;
        return next(context);
    });
}
