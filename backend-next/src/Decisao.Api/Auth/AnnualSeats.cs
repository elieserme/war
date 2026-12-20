using System.Globalization;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record AnnualSeatOrder(Guid OperationId, int Quantity, DateOnly ActivationDate,
    DateOnly RenewalDate, decimal AnnualUnitPrice, decimal ExpectedTotal);

internal sealed partial class AuthFlow
{
    internal async Task<IResult> AnnualSeats(int quantity, AnnualSeatOrder? order = null)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (quantity < 1 || order?.OperationId == Guid.Empty) return Error(422, "invalid_seat_order");
        if (order != null) await TenantBilling.Lock(db, ct);
        if (!Owner || !await db.Database.SqlQuery<bool>(
            $"SELECT reporting.owns_all_companies({user.Id}) AS \"Value\"").SingleAsync(ct))
            return Error(403, "forbidden");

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

        static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
        IResult View(Guid? invoiceId) => Results.Ok(new {
            operationId = order?.OperationId, invoiceId, charge.Quantity, charge.CycleStart, charge.RenewalDate,
            charge.ActivationDate, charge.CycleDays, charge.RemainingDays,
            annualUnitPrice = Money(charge.AnnualUnitPrice), total = Money(charge.Total)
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
