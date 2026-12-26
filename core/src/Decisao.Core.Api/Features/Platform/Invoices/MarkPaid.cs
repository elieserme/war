using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> MarkInvoicePaidAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var note = PlatformShared.GetString(body, "note");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "note", note, 500);
        errors.ThrowIfAny();

        var trimmedNote = note!.Trim();
        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await PlatformBillingLogic.LockSubscriptionForInvoiceAsync(conn, tx, id, tok);

            var sel = conn.Sql("select number, status, total from invoice where id = $1 for update", tx);

            long number;
            string status;
            decimal total;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                total = r.GetDecimal(2);
            }

            if (status != "open")
                throw ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");

            await PlatformBillingLogic.MarkInvoicePaidAsync(conn, tx, settings, id, "manual", total, null, trimmedNote, now, tok);
            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, company, now, tok);

            var data = new JsonObject
            {
                ["note"] = trimmedNote,
                ["total"] = PlatformShared.FormatMoney(total),
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.marked_paid", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }
}
