using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Support;

public sealed record CreateContactMessageRequest(
    [property: Required, StringLength(255, MinimumLength = 2)] string Name,
    [property: Required, EmailAddress, StringLength(255)] string Email,
    [property: StringLength(40)] string? Phone,
    [property: Required, StringLength(200, MinimumLength = 3)] string Subject,
    [property: Required, StringLength(10000, MinimumLength = 5)] string Message,
    string? Locale = "pt-br");

public sealed record ContactMessageCreatedResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("number")] long Number,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public static class SupportAndContactEndpoints
{
    public static void MapSupportAndContactEndpoints(this IEndpointRouteBuilder routes)
    {
        Platform.PlatformSupportFiscalEndpoints.MapCompanySupport(routes);

        routes.MapPost("/v1/contact", SubmitContactAsync)
            .WithTags("Contact")
            .WithSummary("Public marketing website contact form submission");
    }

    private static async Task<IResult> SubmitContactAsync(
        HttpContext ctx,
        CreateContactMessageRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var locale = (req.Locale ?? "pt-br").Trim().ToLowerInvariant();
        if (locale is not ("pt-br" or "en" or "es"))
            locale = "pt-br";

        var ip = ctx.Connection.RemoteIpAddress?.ToString();
        var id = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                insert into contact_message (
                    id, name, email, phone, subject, message, locale, status, ip, last_activity_at, created_at, updated_at)
                values ($1, $2, $3, $4, $5, $6, $7, 'open', $8, $9, $9, $9)
                returning number
                """, conn, tx);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(req.Name.Trim());
            cmd.Parameters.AddWithValue(req.Email.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue((object?)req.Phone?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue(req.Subject.Trim());
            cmd.Parameters.AddWithValue(req.Message.Trim());
            cmd.Parameters.AddWithValue(locale);
            cmd.Parameters.AddWithValue((object?)ip ?? DBNull.Value);
            cmd.Parameters.AddWithValue(now);
            var number = (long)(await cmd.ExecuteScalarAsync(token) ?? 0L);

            return new ContactMessageCreatedResponse(id.ToString(), number, "open", FormatInstant(now));
        }, ct);

        return Results.Json(created, AppJsonContext.Default.ContactMessageCreatedResponse, statusCode: StatusCodes.Status201Created);
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
