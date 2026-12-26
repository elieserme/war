using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> CreateTicketAsync(
        HttpContext ctx,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var msg = await ReadTicketInputAsync(ctx, opening: true, ct);

        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(msg.CompanyId))
            errors.Add("companyId", "não deve ser nulo");
        if (msg.UserId is null)
            errors.Add("userId", "não deve ser nulo");
        errors.ThrowIfAny();

        var (companyExists, userInCompany, userEmail, userName, companyName) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            string? cName = null;
            {
                var cCmd = conn.Sql("select trade_name from company where id = $1");
                cName = await cCmd.ExecuteScalarAsync([msg.CompanyId], tok) as string;
            }
            if (cName is null)
                return (false, false, (string?)null, (string?)null, (string?)null);

            var uCmd = conn.Sql("""
                select u.email, u.name
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where uc.company_id = $1 and uc.user_id = $2
                """);
            await using var r = await uCmd.ExecuteReaderAsync([msg.CompanyId, msg.UserId!.Value], cancellationToken: tok);
            if (!await r.ReadAsync(tok))
                return (true, false, (string?)null, (string?)null, cName);

            return (true, true, r.GetString(0), r.GetString(1), cName);
        }, ct);

        if (!companyExists)
            throw ProblemException.Invalid("companyId", "empresa não encontrada");
        if (!userInCompany)
            throw ProblemException.Invalid("userId", "não é usuário da empresa");

        var ticketId = Guid.CreateVersion7();
        var storedFiles = await StoreTicketFilesAsync(storage, msg.CompanyId, ticketId, msg.Files, ct);

        try
        {
            await db.WriteGlobalAsync(async (conn, tx, tok) =>
            {
                var now = DateTimeOffset.UtcNow;
                var accCmd = conn.Sql("select name from platform_account where id = $1", tx);
                var authorName = await accCmd.ExecuteScalarAsync([caller.AccountId], tok) as string ?? caller.Email;

                var tCmd = conn.Sql("""
                    insert into support_ticket (
                        id, company_id, user_id, subject, category, status, opened_by, account_id,
                        last_message_at, created_at, updated_at)
                    values ($1, $2, $3, $4, $5, 'waiting_user', 'operator', $6, $7, $7, $7)
                    returning number
                    """, tx);
                var number = (long)(await tCmd.ExecuteScalarAsync([
                    ticketId,
                    msg.CompanyId,
                    msg.UserId!.Value,
                    msg.Subject.Trim(),
                    msg.Category,
                    caller.AccountId,
                    now
                ], tok) ?? 0L);

                await InsertTicketMessageAsync(conn, tx, ticketId, "operator", null, caller.AccountId, authorName, msg.Body.Trim(), storedFiles, now, tok);

                if (!string.IsNullOrEmpty(userEmail))
                {
                    await PlatformShared.EnqueueMailAsync(conn, tx, msg.CompanyId, userEmail, "support_created",
                        BuildTicketMailPayload(number, companyName!, msg.Subject.Trim(), msg.Category, msg.Body.Trim(), userName ?? "",
                            $"{settings.WebUrl.TrimEnd('/')}/support/{ticketId}"), now, tok);
                }

                await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_opened", "support_ticket", ticketId.ToString(),
                    new JsonObject { ["number"] = number, ["company"] = msg.CompanyId, ["subject"] = msg.Subject.Trim() }, now, tok);
                return true;
            }, ct);
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, storedFiles);
            throw;
        }

        ctx.Response.Headers.Location = "/v1/platform/support/tickets/" + ticketId;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, ticketId, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }
}
