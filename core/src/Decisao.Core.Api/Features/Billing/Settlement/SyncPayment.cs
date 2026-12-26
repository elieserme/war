using System.Globalization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<string> SyncPaymentAsync(
        DbSession db,
        AppSettings settings,
        ILogger logger,
        MpPayment payment,
        CancellationToken ct)
    {
        if (!Guid.TryParse(payment.ExternalReference, out var invoiceId))
            return "external_reference is not an invoice";

        var companyId = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("select company_id from invoice where id = $1");
            return await cmd.ExecuteScalarAsync([invoiceId], token) as string;
        }, ct);

        if (string.IsNullOrEmpty(companyId))
            return "invoice not found";

        var duplicate = false;
        var note = string.Empty;
        long invoiceNumber = 0;
        string invoiceStatus = string.Empty;

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            // Lock in the same order as the invoice cycle. Concurrent confirmations must see the settled invoice.
            var sub = await LoadSubscriptionLockedAsync(conn, tx, companyId, token);
            var inv = await FindInvoiceAsync(conn, invoiceId, companyId, token, tx);
            if (inv is null)
            {
                note = "invoice not found";
                return true;
            }

            invoiceNumber = inv.Number;
            invoiceStatus = inv.Status;

            if (payment.Status is "refunded" or "charged_back" &&
                !string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal))
                await RecordNoticeAsync(conn, tx, companyId, invoiceId, payment, token);

            switch (payment.Status)
            {
                case "approved" when inv.Status == "open" && payment.TransactionAmount < inv.Total:
                    note = string.Create(CultureInfo.InvariantCulture,
                        $"payment {payment.Id} approved for {payment.TransactionAmount:0.00}, below invoice {inv.Number} total {inv.Total:0.00}: ignored");
                    logger.LogWarning("Billing underpayment ignored: payment {Payment}, invoice {Invoice}, paid {Paid}, total {Total}",
                        payment.Id, inv.Id, payment.TransactionAmount, inv.Total);
                    break;

                case "approved" when inv.Status == "open":
                    await MarkInvoicePaidAsync(conn, tx, settings, inv, payment.Method, payment.TransactionAmount, payment.Id, null, now, token);
                    if (sub is not null)
                        await SettleSubscriptionAsync(conn, tx, settings, sub, now, token);
                    break;

                case "approved" when string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal):
                    break;

                case "approved":
                    duplicate = true;
                    break;

                case "refunded" or "charged_back"
                    when inv.Status == "paid" && string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal) && RefundableAmount(inv) > 0:
                    var reason = payment.Status == "charged_back"
                        ? "Contestação do pagamento (chargeback)"
                        : "Estornado no Mercado Pago";
                    await RecordRefundAsync(conn, tx, inv, RefundableAmount(inv), reason, null, null, now, token);
                    break;
            }

            return true;
        }, ct);

        // A second payment has a different provider ID. Refund it only after releasing the database locks.
        if (duplicate)
        {
            note = $"payment {payment.Id} approved for invoice {invoiceNumber}, which is {invoiceStatus}: refunded";
            if (!string.IsNullOrEmpty(settings.MercadoPagoAccessToken))
                await MpRefundPaymentAsync(settings, payment.Id, amount: null, idempotencyKey: "duplicate-" + payment.Id, ct);
        }

        return note;
    }
}
