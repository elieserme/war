using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task InsertTicketMessageAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid ticketId,
        string author,
        Guid? userId,
        Guid? accountId,
        string authorName,
        string body,
        List<StoredTicketFile> files,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var msgId = Guid.CreateVersion7();
        {
            var cmd = conn.Sql("""
                insert into support_message (id, ticket_id, author, user_id, account_id, author_name, body, created_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8)
                """, tx);
            await cmd.ExecuteAsync([
                msgId,
                ticketId,
                author,
                PgSql.Typed(NpgsqlDbType.Uuid, userId),
                PgSql.Typed(NpgsqlDbType.Uuid, accountId),
                authorName,
                body,
                now
            ], ct);
        }

        var position = 0;
        foreach (var f in files)
        {
            var aCmd = conn.Sql("""
                insert into support_attachment (id, message_id, file_name, content_type, size_bytes, storage_key, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """, tx);
            await aCmd.ExecuteAsync([f.Id, msgId, f.Name, f.ContentType, f.Size, f.Key, now.AddTicks(10 * position++)], ct);
        }
    }

    private static JsonObject BuildTicketMailPayload(
        long number,
        string companyName,
        string subject,
        string category,
        string body,
        string userName,
        string link)
    {
        var trimmed = body.Trim();
        var runes = trimmed.EnumerateRunes().ToList();
        var excerpt = runes.Count > 600 ? string.Concat(runes.Take(600).Select(r => r.ToString())) + "…" : trimmed;
        return new JsonObject
        {
            ["number"] = number.ToString(CultureInfo.InvariantCulture),
            ["company"] = companyName,
            ["subject"] = subject,
            ["category"] = TicketCategories.GetValueOrDefault(category, category),
            ["excerpt"] = excerpt,
            ["link"] = link,
            ["name"] = userName
        };
    }

    private static async Task<JsonObject> LoadTicketDetailAsync(
        NpgsqlConnection conn,
        IFileStorage storage,
        AppSettings settings,
        Guid id,
        CancellationToken ct, CallerContext? caller = null)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select t.id, t.number, t.company_id, c.trade_name, t.user_id, u.name, u.email,
                       t.subject, t.category, t.status, t.opened_by, t.last_message_at,
                       (select m.author from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1),
                       (select count(*) from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id),
                       t.created_at, t.closed_at
                from support_ticket t
                join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                left join custom_user u on u.id = t.user_id
                where t.id = $1 and ($2::text is null or (t.company_id = $2 and (t.tenant_id, t.company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null)))
                    and ($3::uuid is null or t.user_id = $3)
                """);
            await using var r = await cmd.ExecuteReaderAsync([
                id,
                PgSql.Typed(NpgsqlDbType.Text, caller?.CompanyId),
                PgSql.Typed(NpgsqlDbType.Uuid, caller is null || caller.Can("support.manage") ? DBNull.Value : (object)caller.UserId)
            ], cancellationToken: ct);
            if (await r.ReadAsync(ct))
                view = ReadTicketSummary(r);
        }

        if (view is null)
            throw ProblemException.NotFound("Chamado de suporte não encontrado.");

        var msgList = new List<(Guid MsgId, JsonObject Obj)>();
        {
            var mCmd = conn.Sql("""
                select id, author, author_name, body, created_at
                from support_message
                where ticket_id = $1 and ($2::uuid is null or (tenant_id = $3 and company_uuid = $2))
                order by created_at asc, id asc
                """);
            await using var r = await mCmd.ExecuteReaderAsync([
                id,
                PgSql.Typed(NpgsqlDbType.Uuid, caller?.CompanyUuid),
                PgSql.Typed(NpgsqlDbType.Uuid, caller?.TenantId)
            ], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var mid = r.GetGuid(0);
                msgList.Add((mid, new JsonObject
                {
                    ["id"] = mid.ToString(),
                    ["author"] = r.GetString(1),
                    ["authorName"] = r.GetString(2),
                    ["body"] = r.GetString(3),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(4)),
                    ["attachments"] = new JsonArray()
                }));
            }
        }

        if (msgList.Count > 0)
        {
            var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
            var msgMap = msgList.ToDictionary(x => x.MsgId, x => (JsonArray)x.Obj["attachments"]!);
            var aCmd = conn.Sql("""
                select id, message_id, file_name, content_type, size_bytes, storage_key
                from support_attachment
                where message_id = any($1) and ($2::uuid is null or (tenant_id = $3 and company_uuid = $2))
                order by created_at asc, id asc
                """);
            await using var r = await aCmd.ExecuteReaderAsync([
                msgMap.Keys.ToArray(),
                PgSql.Typed(NpgsqlDbType.Uuid, caller?.CompanyUuid),
                PgSql.Typed(NpgsqlDbType.Uuid, caller?.TenantId)
            ], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var mid = r.GetGuid(1);
                if (msgMap.TryGetValue(mid, out var arr))
                {
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["fileName"] = r.GetString(2),
                        ["contentType"] = r.GetString(3),
                        ["size"] = r.GetInt32(4),
                        ["url"] = storage.GetUrl(r.GetString(5), ttl)
                    });
                }
            }
        }

        var messagesArr = new JsonArray();
        foreach (var item in msgList) messagesArr.Add((JsonNode)item.Obj);
        view["messages"] = messagesArr;
        return view;
    }
}
