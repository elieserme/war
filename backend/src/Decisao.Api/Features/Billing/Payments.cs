using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

/// <summary>Brings the payments of Mercado Pago to the invoices</summary>
public sealed class Payments(AppDbContext db, AppSettings settings, AccessCache accesses, ILogger<Payments> log)
{
    /// <summary>
    /// Brings a payment of Mercado Pago to its invoice (the external reference): approved pays
    /// the open invoice and settles the subscription; refunded or charged back (by the panel of
    /// Mercado Pago, or a dispute) refunds what was left of a paid one. An approved payment of
    /// an invoice no longer open (a second Pix, a payment of a voided invoice) is refunded whole
    /// at Mercado Pago: the company is never charged twice. Note says what was done with such a
    /// payment.
    /// </summary>
    public async Task<(Invoice? Invoice, string Note)> Sync(MpPayment p, CancellationToken ct = default)
    {
        if (!Guid.TryParse(p.ExternalReference, out var id))
        {
            return (null, "external_reference is not an invoice");
        }
        var company = await db.Invoices.AsNoTracking().Where(i => i.Id == id).Select(i => i.CompanyId).FirstOrDefaultAsync(ct);
        if (company is null)
        {
            return (null, "invoice not found");
        }
        db.ChangeTracker.Clear();
        var changed = false;
        var duplicate = false;
        var note = "";
        Invoice inv;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var tx = new BillingTx(db, settings, Clock.Now());
            // The subscription first, then the invoice (the order of every change of the billing)
            var s = await Subscriptions.Load(db, company, true, tx.Now, ct);
            inv = await db.Invoices.FromSql($"select * from invoice where id = {id} for update").FirstAsync(ct);
            switch (p.Status)
            {
                // Less than the invoice does not pay it (a payment made by hand, or tampered with)
                case "approved" when inv.Status == "open" && p.TransactionAmount < inv.Total:
                    note = FormattableString.Invariant(
                        $"payment {p.Id} approved for {p.TransactionAmount:0.00}, below invoice {inv.Number} total {inv.Total:0.00}: ignored");
                    log.LogWarning("Billing underpayment ignored: payment {Payment}, invoice {Invoice}, paid {Paid}, total {Total}", p.Id, inv.Id,
                        p.TransactionAmount, inv.Total);
                    break;
                case "approved" when inv.Status == "open":
                    await Invoices.MarkPaid(tx, inv, p.Method, p.TransactionAmount, p.Id, null, ct);
                    if (s is not null)
                    {
                        changed = await Invoices.Settle(tx, s, ct);
                    }
                    break;
                case "approved" when inv.MpPaymentId == p.Id:
                    break;
                case "approved":
                    duplicate = true;
                    break;
                case "refunded" or "charged_back"
                    when inv.Status == "paid" && inv.MpPaymentId == p.Id && Invoices.Refundable(inv) > 0:
                    var reason = p.Status == "charged_back" ? "Contestação do pagamento (chargeback)" : "Estornado no Mercado Pago";
                    await Invoices.RecordRefund(tx, inv, Invoices.Refundable(inv), reason, null, null, ct);
                    break;
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        if (changed)
        {
            accesses.Invalidate();
        }
        if (duplicate)
        {
            note = $"payment {p.Id} approved for invoice {inv.Number}, which is {inv.Status}: refunded";
            var mp = MercadoPago.Of(settings)
                ?? throw new InvalidOperationException($"payment {p.Id} to refund, without Mercado Pago");
            await mp.RefundPayment(p.Id, null, "duplicate-" + p.Id, ct);
        }
        return (inv, note);
    }
}
