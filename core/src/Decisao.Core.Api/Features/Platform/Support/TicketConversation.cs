using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> ReplyTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var msg = await ReadTicketInputAsync(ctx, opening: false, ct);

        var companyId = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("select company_id from support_ticket where id = $1");
            return await cmd.ExecuteScalarAsync([id], tok) as string;
        }, ct) ?? throw ProblemException.NotFound("Chamado de suporte não encontrado.");

        var storedFiles = await StoreTicketFilesAsync(storage, companyId, id, msg.Files, ct);
        try
        {
            await db.WriteGlobalAsync(async (conn, tx, tok) =>
            {
                var now = DateTimeOffset.UtcNow;
                var sel = conn.Sql("""
                    select t.number, t.company_id, c.trade_name, t.subject, t.category, u.email, u.name
                    from support_ticket t
                    join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                    left join custom_user u on u.id = t.user_id
                    where t.id = $1
                    for update of t
                    """, tx);

                long number;
                string cId, cName, subject, category;
                string? uEmail, uName;
                await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
                {
                    if (!await r.ReadAsync(tok))
                        throw ProblemException.NotFound("Chamado de suporte não encontrado.");
                    number = r.GetInt64(0);
                    cId = r.GetString(1);
                    cName = r.GetString(2);
                    subject = r.GetString(3);
                    category = r.GetString(4);
                    uEmail = r.IsDBNull(5) ? null : r.GetString(5);
                    uName = r.IsDBNull(6) ? null : r.GetString(6);
                }

                var accCmd = conn.Sql("select name from platform_account where id = $1", tx);
                var authorName = await accCmd.ExecuteScalarAsync([caller.AccountId], tok) as string ?? caller.Email;

                var upd = conn.Sql("""
                    update support_ticket
                    set status = 'waiting_user', closed_at = null, closed_by = null, last_message_at = $1, updated_at = $1
                    where id = $2
                    """, tx);
                await upd.ExecuteAsync([now, id], tok);

                await InsertTicketMessageAsync(conn, tx, id, "operator", null, caller.AccountId, authorName, msg.Body.Trim(), storedFiles, now, tok);

                if (!string.IsNullOrEmpty(uEmail))
                {
                    await PlatformShared.EnqueueMailAsync(conn, tx, cId, uEmail, "support_reply",
                        BuildTicketMailPayload(number, cName, subject, category, msg.Body.Trim(), uName ?? "",
                            $"{settings.WebUrl.TrimEnd('/')}/support/{id}"), now, tok);
                }

                await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_replied", "support_ticket", id.ToString(),
                    new JsonObject { ["number"] = number, ["company"] = cId }, now, tok);
                return true;
            }, ct);
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, storedFiles);
            throw;
        }

        ctx.Response.Headers.Location = "/v1/platform/support/tickets/" + id;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }

    private static async Task<IResult> CloseTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("""
                select t.number, t.company_id, c.trade_name, t.subject, t.category, t.status, u.email, u.name
                from support_ticket t
                join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                left join custom_user u on u.id = t.user_id
                where t.id = $1
                for update of t
                """, tx);

            long number;
            string cId, cName, subject, category, status;
            string? uEmail, uName;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Chamado de suporte não encontrado.");
                number = r.GetInt64(0);
                cId = r.GetString(1);
                cName = r.GetString(2);
                subject = r.GetString(3);
                category = r.GetString(4);
                status = r.GetString(5);
                uEmail = r.IsDBNull(6) ? null : r.GetString(6);
                uName = r.IsDBNull(7) ? null : r.GetString(7);
            }

            if (status == "closed")
                throw ProblemException.Conflict("ticket_closed", "O chamado já está encerrado.");

            var upd = conn.Sql("""
                update support_ticket
                set status = 'closed', closed_at = $1, closed_by = $2, updated_at = $1
                where id = $3
                """, tx);
            await upd.ExecuteAsync([now, caller.AccountId, id], tok);

            if (!string.IsNullOrEmpty(uEmail))
            {
                await PlatformShared.EnqueueMailAsync(conn, tx, cId, uEmail, "support_closed",
                    BuildTicketMailPayload(number, cName, subject, category, "", uName ?? "",
                        $"{settings.WebUrl.TrimEnd('/')}/support/{id}"), now, tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_closed", "support_ticket", id.ToString(),
                new JsonObject { ["number"] = number, ["company"] = cId }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }
}
