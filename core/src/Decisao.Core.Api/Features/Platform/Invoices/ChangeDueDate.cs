using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> ChangeInvoiceDueDateAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetDateTimeOffset(body, "dueAt", out var dueAt) || dueAt is null)
            throw ProblemException.Invalid("dueAt", "não deve ser nulo");
        if (dueAt.Value <= DateTimeOffset.UtcNow)
            throw ProblemException.Invalid("dueAt", "deve ser uma data futura");

        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await PlatformBillingLogic.LockSubscriptionForInvoiceAsync(conn, tx, id, tok);

            var sel = conn.Sql("select number, status, due_at from invoice where id = $1 for update", tx);

            long number;
            string status;
            DateTimeOffset oldDue;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                oldDue = r.GetFieldValue<DateTimeOffset>(2);
            }

            if (status != "open")
                throw ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");

            var upd = conn.Sql("""
                update invoice
                set due_at = $1, due_soon_sent_at = null, overdue_sent_at = null, read_only_sent_at = null, updated_at = $2
                where id = $3
                """, tx);
            await upd.ExecuteAsync([dueAt.Value, now, id], tok);

            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, company, now, tok);

            var data = new JsonObject
            {
                ["from"] = PlatformShared.FormatInstant(oldDue),
                ["to"] = PlatformShared.FormatInstant(dueAt.Value),
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.due_changed", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }
}
