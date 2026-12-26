using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const string DefaultReplyMail = "info@decisao.net";

    private static async Task<IResult> ReplyContactAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var req = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var body = PlatformShared.GetString(req, "body");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "body", body, MaxBodyLen);
        errors.ThrowIfAny();

        var trimmed = body!.Trim();
        var replyMail = string.IsNullOrWhiteSpace(settings.SupportEmail) ? DefaultReplyMail : settings.SupportEmail.Trim();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select number, name, email, subject from contact_message where id = $1 for update", tx);

            long number;
            string senderName, senderEmail, subject;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Mensagem de contato não encontrada.");
                number = r.GetInt64(0);
                senderName = r.GetString(1);
                senderEmail = r.GetString(2);
                subject = r.GetString(3);
            }

            var accCmd = conn.Sql("select name from platform_account where id = $1", tx);
            var authorName = await accCmd.ExecuteScalarAsync([caller.AccountId], tok) as string ?? caller.Email;

            var ins = conn.Sql("""
                insert into contact_reply (id, contact_id, account_id, author_name, body, created_at)
                values ($1, $2, $3, $4, $5, $6)
                """, tx);
            await ins.ExecuteAsync([Guid.CreateVersion7(), id, caller.AccountId, authorName, trimmed, now], tok);

            var upd = conn.Sql("""
                update contact_message
                set status = 'replied', replied_at = $1, last_activity_at = $1, closed_at = null, closed_by = null, updated_at = $1
                where id = $2
                """, tx);
            await upd.ExecuteAsync([now, id], tok);

            await PlatformShared.EnqueueMailAsync(conn, tx, null, senderEmail, "contact_reply", new JsonObject
            {
                ["number"] = number.ToString(CultureInfo.InvariantCulture),
                ["name"] = senderName,
                ["subject"] = subject,
                ["author"] = authorName,
                ["reply"] = trimmed,
                ["replyEmail"] = replyMail
            }, now, tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "contact.replied", "contact_message", id.ToString(),
                new JsonObject { ["number"] = number, ["email"] = senderEmail }, now, tok);
            return true;
        }, ct);

        ctx.Response.Headers.Location = "/v1/platform/contacts/" + id;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }

    private static async Task<JsonObject> LoadContactDetailAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select id, number, name, email, phone, subject, message, locale, status, ip,
                       last_activity_at, replied_at, closed_at, created_at
                from contact_message
                where id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                view = new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["number"] = r.GetInt64(1),
                    ["name"] = r.GetString(2),
                    ["email"] = r.GetString(3),
                    ["phone"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["subject"] = r.GetString(5),
                    ["locale"] = r.GetString(7),
                    ["status"] = r.GetString(8),
                    ["replyCount"] = 0L,
                    ["lastActivityAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(10)),
                    ["repliedAt"] = r.IsDBNull(11) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
                    ["closedAt"] = r.IsDBNull(12) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(12)),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(13)),
                    ["message"] = r.GetString(6),
                    ["ip"] = r.IsDBNull(9) ? null : r.GetString(9)
                };
            }
        }

        if (view is null)
            throw ProblemException.NotFound("Mensagem de contato não encontrada.");

        var replies = new JsonArray();
        {
            var rCmd = conn.Sql("""
                select id, author_name, body, created_at
                from contact_reply
                where contact_id = $1
                order by created_at asc, id asc
                """);
            await using var r = await rCmd.ExecuteReaderAsync([id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                replies.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["authorName"] = r.GetString(1),
                    ["body"] = r.GetString(2),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(3))
                });
            }
        }

        view["replyCount"] = (long)replies.Count;
        view["replies"] = replies;
        return view;
    }
}
