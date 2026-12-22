using System.Globalization;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record AnnualSeatOrder(Guid OperationId, int Quantity, DateOnly ActivationDate,
    DateOnly RenewalDate, decimal AnnualUnitPrice, decimal ExpectedTotal);

internal sealed partial class AuthFlow
{
    /// <summary>Checks ownership across the tenant from the paying company before billing changes.</summary>
    private async Task<bool> CanManageBilling() => Owner && await db.Database.SqlQuery<bool>(
        $"SELECT reporting.owns_all_companies({user.Id}) AS \"Value\"").SingleAsync(ct);

    /// <summary>Formats a seat charge as a decimal string for the billing contract.</summary>
    private static string SeatMoney(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>Lists refund notices that still need a billing decision.</summary>
    internal async Task<IResult> RefundReviews()
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner) return Error(403, "forbidden");
        var rows = await TenantBilling.PendingNotices(db)
            .GroupBy(x => x.InvoiceId)
            .Select(g => new { InvoiceId = g.Key, Amount = g.Max(x => x.CumulativeAmount),
                LastReceivedAt = g.Max(x => x.ReceivedAt) })
            .OrderByDescending(x => x.LastReceivedAt).ThenBy(x => x.InvoiceId).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new { x.InvoiceId, x.LastReceivedAt, pendingRefundAmount = SeatMoney(x.Amount),
            reviewReference = $"{membership.TenantId:D}/{membership.CompanyId:D}/{x.InvoiceId:D}" }));
    }

    /// <summary>Reads annual capacity changes and their invoice history.</summary>
    internal async Task<IResult> AnnualSeatHistory(Guid? after)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!await CanManageBilling()) return Error(403, "forbidden");
        if (!await db.Set<AnnualSeatCycle>().AnyAsync(ct)) return Error(404, "not_found");

        const int size = 10;
        var notices = TenantBilling.PendingNotices(db);
        var addons = db.Set<SeatAddon>().AsNoTracking();
        if (after is Guid cursor)
        {
            var last = await addons.SingleOrDefaultAsync(x => x.OperationId == cursor, ct);
            if (last == null) return Error(422, "invalid_cursor");
            addons = addons.Where(x => x.ActivationDate < last.ActivationDate ||
                (x.ActivationDate == last.ActivationDate && x.OperationId.CompareTo(cursor) < 0));
        }

        // All four inputs are scoped to the same payer and read from one snapshot.
        var query = from addon in addons
                    join cycle in db.Set<AnnualSeatCycle>()
                        on new { addon.TenantId, addon.CompanyId, addon.StartDate }
                        equals new { cycle.TenantId, cycle.CompanyId, cycle.StartDate }
                    join invoice in db.Set<BillingInvoice>()
                        on new { addon.TenantId, addon.CompanyId, addon.InvoiceId }
                        equals new { invoice.TenantId, invoice.CompanyId, InvoiceId = (Guid?)invoice.Id } into bills
                    from bill in bills.DefaultIfEmpty()
                    join payment in db.Set<ApprovedPayment>()
                        on new { addon.TenantId, addon.CompanyId, addon.InvoiceId }
                        equals new { payment.TenantId, payment.CompanyId, InvoiceId = (Guid?)payment.InvoiceId } into payments
                    from paid in payments.DefaultIfEmpty()
                    join refund in db.Set<PaymentRefund>()
                        on new { addon.TenantId, addon.CompanyId, ApprovedPaymentId = paid.Id }
                        equals new { refund.TenantId, refund.CompanyId, refund.ApprovedPaymentId } into refunds
                    from reversed in refunds.DefaultIfEmpty()
                    orderby addon.ActivationDate descending, addon.OperationId descending
                    select new { addon.OperationId, addon.InvoiceId, addon.Quantity, addon.ActivationDate,
                        addon.StartDate, addon.RenewalDate, cycle.AnnualUnitPrice,
                        Total = (decimal?)bill.Total, PaidAt = (DateTime?)paid.ApprovedAt,
                        Pending = notices.Where(x => x.InvoiceId == addon.InvoiceId)
                            .Max(x => (decimal?)x.CumulativeAmount),
                        Credit = db.Set<RefundCredit>().Where(x => x.ApprovedPaymentId == paid.Id)
                            .Max(x => (decimal?)x.CumulativeAmount),
                        RefundedAt = (DateTime?)reversed.RefundedAt };
        var rows = await query.Take(size + 1).ToListAsync(ct);
        var items = rows.Take(size).Select(row => new {
            row.OperationId, row.InvoiceId, row.Quantity, row.ActivationDate, cycleStart = row.StartDate,
            row.RenewalDate, annualUnitPrice = SeatMoney(row.AnnualUnitPrice),
            cycleDays = row.RenewalDate.DayNumber - row.StartDate.DayNumber,
            remainingDays = row.RenewalDate.DayNumber - row.ActivationDate.DayNumber,
            total = SeatMoney(row.Total ?? 0m), row.PaidAt,
            row.RefundedAt,
            pendingRefundAmount = row.Pending.HasValue ? SeatMoney(row.Pending.Value) : null,
            refundedAmount = SeatMoney((row.RefundedAt != null ? row.Total : row.Credit) ?? 0m),
            status = row.InvoiceId == null ? "no_charge" : row.RefundedAt != null ? "refunded" :
                row.Credit != null ? "partially_refunded" :
                row.PaidAt == null ? "open" : "paid"
        });
        return Results.Ok(new { items, next = rows.Count > size ? rows[size - 1].OperationId : (Guid?)null });
    }

    /// <summary>Handles the annual seat quote or confirmation under the payer's authority.</summary>
    internal async Task<IResult> AnnualSeats(int quantity, AnnualSeatOrder? order = null)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (quantity < 1 || order?.OperationId == Guid.Empty) return Error(422, "invalid_seat_order");
        if (order != null) await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Sao_Paulo"));
        var prior = order == null ? null : await db.Set<SeatAddon>()
            .SingleOrDefaultAsync(a => a.OperationId == order.OperationId, ct);
        var activation = prior?.ActivationDate ?? today;
        var cycle = await db.Set<AnnualSeatCycle>().SingleOrDefaultAsync(
            x => x.StartDate <= activation && activation < x.RenewalDate, ct);
        if (cycle == null) return Error(409, "annual_cycle_unavailable");

        AnnualSeatCharge charge;
        try
        {
            charge = AnnualSeatCharge.Calculate(cycle.StartDate, cycle.RenewalDate, activation, quantity, cycle.AnnualUnitPrice);
        }
        catch (ArgumentOutOfRangeException) { return Error(422, "invalid_seat_order"); }

        // Returns the capacity and price used for this decision with any resulting invoice.
        IResult View(Guid? invoiceId) => Results.Ok(new {
            operationId = order?.OperationId, invoiceId, charge.Quantity, charge.CycleStart, charge.RenewalDate,
            charge.ActivationDate, charge.CycleDays, charge.RemainingDays,
            annualUnitPrice = SeatMoney(charge.AnnualUnitPrice), total = SeatMoney(charge.Total)
        });

        if (order == null) return View(null);
        if (prior != null && prior.Quantity != quantity || order.ExpectedTotal != charge.Total ||
            order.ActivationDate != activation || order.RenewalDate != cycle.RenewalDate ||
            order.AnnualUnitPrice != cycle.AnnualUnitPrice)
            return Error(409, prior == null ? "seat_quote_changed" : "seat_operation_conflict");
        if (prior != null) return View(prior.InvoiceId);

        var scope = db.Scope;
        Guid? invoiceId = null;
        if (charge.Total > 0)
        {
            invoiceId = Ids.New();
            db.Add(new BillingInvoice(scope.TenantId, scope.CompanyId, invoiceId.Value, charge.Total));
        }
        db.Add(new SeatAddon(scope.TenantId, scope.CompanyId, order.OperationId, cycle.StartDate,
            cycle.RenewalDate, activation, quantity, invoiceId));
        return View(invoiceId);
    }
}
