using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    internal static void MapCompanySupport(IEndpointRouteBuilder routes)
    {
        var support = routes.MapGroup("/v1/support").WithTags("Support");
        support.MapGet("/tickets", ListCompanyTicketsAsync).WithSummary("List accessible support tickets");
        support.MapGet("/tickets/{id:guid}", GetCompanyTicketAsync).WithSummary("Read a support ticket");
        support.MapPost("/tickets", OpenCompanyTicketAsync).WithSummary("Open a support ticket");
        support.MapPost("/tickets/{id:guid}/messages", ReplyCompanyTicketAsync).WithSummary("Reply to a support ticket");
    }

    private static async Task<IResult> ListCompanyTicketsAsync(HttpContext ctx, DbSession db, CancellationToken ct) =>
        await QueryTicketsAsync(ctx, db, await AuthHelpers.AuthenticateAsync(ctx, ct), ct);

    private static async Task<IResult> GetCompanyTicketAsync(HttpContext ctx, Guid id, DbSession db,
        IFileStorage storage, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var detail = await db.ReadAsync(caller.CompanyId,
            (conn, token) => LoadTicketDetailAsync(conn, storage, settings, id, token, caller), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static Task<IResult> OpenCompanyTicketAsync(HttpContext ctx, DbSession db,
        IFileStorage storage, AppSettings settings, CancellationToken ct) =>
        WriteCompanyTicketAsync(ctx, Guid.CreateVersion7(), true, db, storage, settings, ct);

    private static Task<IResult> ReplyCompanyTicketAsync(HttpContext ctx, Guid id, DbSession db,
        IFileStorage storage, AppSettings settings, CancellationToken ct) =>
        WriteCompanyTicketAsync(ctx, id, false, db, storage, settings, ct);

    private static async Task<IResult> WriteCompanyTicketAsync(HttpContext ctx, Guid id, bool opening,
        DbSession db, IFileStorage storage, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var msg = await ReadTicketInputAsync(ctx, opening, ct);
        var files = await StoreTicketFilesAsync(storage, caller.CompanyId, id, msg.Files, ct);
        var committed = false;
        try
        {
            await db.WriteGlobalAsync(async (conn, tx, token) =>
            {
                var now = DateTimeOffset.UtcNow;
                await using var names = new NpgsqlCommand("""
                    select c.trade_name, u.name from company c join custom_user u on u.id = $2
                    where c.id = $1
                    """, conn, tx);
                names.Parameters.AddWithValue(caller.CompanyId);
                names.Parameters.AddWithValue(caller.UserId);
                string company, author;
                await using (var r = await names.ExecuteReaderAsync(token))
                {
                    if (!await r.ReadAsync(token)) throw ProblemException.NotFound("Empresa");
                    company = r.GetString(0);
                    author = r.GetString(1);
                }

                var subject = msg.Subject.Trim();
                var category = msg.Category;
                long number;
                if (opening)
                {
                    await using var create = new NpgsqlCommand("""
                        insert into support_ticket (id, company_id, user_id, subject, category, status,
                            opened_by, last_message_at, created_at, updated_at)
                        values ($1, $2, $3, $4, $5, 'waiting_support', 'user', $6, $6, $6)
                        returning number
                        """, conn, tx);
                    create.Parameters.AddWithValue(id);
                    create.Parameters.AddWithValue(caller.CompanyId);
                    create.Parameters.AddWithValue(caller.UserId);
                    create.Parameters.AddWithValue(subject);
                    create.Parameters.AddWithValue(category);
                    create.Parameters.AddWithValue(now);
                    number = (long)(await create.ExecuteScalarAsync(token))!;
                }
                else
                {
                    await using var ticket = new NpgsqlCommand("""
                        select number, subject, category, closed_at from support_ticket
                        where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and id = $2 and (user_id = $3 or $4) for update
                        """, conn, tx);
                    ticket.Parameters.AddWithValue(caller.CompanyId);
                    ticket.Parameters.AddWithValue(id);
                    ticket.Parameters.AddWithValue(caller.UserId);
                    ticket.Parameters.AddWithValue(caller.Can("support.manage"));
                    await using (var r = await ticket.ExecuteReaderAsync(token))
                    {
                        if (!await r.ReadAsync(token)) throw ProblemException.NotFound("Chamado");
                        number = r.GetInt64(0);
                        subject = r.GetString(1);
                        category = r.GetString(2);
                        if (!r.IsDBNull(3) && r.GetFieldValue<DateTimeOffset>(3).AddDays(ReopenDays) <= now)
                            throw ProblemException.Conflict("ticket_closed", "O prazo para reabertura terminou.");
                    }
                    await using var update = new NpgsqlCommand("""
                        update support_ticket set status = 'waiting_support', closed_at = null, closed_by = null,
                            last_message_at = $3, updated_at = $3 where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and id = $2
                        """, conn, tx);
                    update.Parameters.AddWithValue(caller.CompanyId);
                    update.Parameters.AddWithValue(id);
                    update.Parameters.AddWithValue(now);
                    await update.ExecuteNonQueryAsync(token);
                }
                await InsertTicketMessageAsync(conn, tx, id, "user", caller.UserId, null, author,
                    msg.Body.Trim(), files, now, token);
                if (!string.IsNullOrWhiteSpace(settings.SupportEmail))
                    await PlatformShared.EnqueueMailAsync(conn, tx, caller.CompanyId, settings.SupportEmail,
                        opening ? "support_opened" : "support_user_reply",
                        BuildTicketMailPayload(number, company, subject, category, msg.Body.Trim(), author,
                            $"{settings.AdminUrl.TrimEnd('/')}/support/{id}"), now, token);
                return true;
            }, ct);
            committed = true;
        }
        finally
        {
            if (!committed) await RemoveStoredFilesAsync(storage, files);
        }
        var detail = await db.ReadAsync(caller.CompanyId,
            (conn, token) => LoadTicketDetailAsync(conn, storage, settings, id, token, caller), ct);
        return PlatformShared.JsonCreated(detail);
    }
}
