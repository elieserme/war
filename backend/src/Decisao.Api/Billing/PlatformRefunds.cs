using System.Globalization;
using Decisao.Domain;
using Decisao.Infrastructure;
using Decisao.Api.Auth;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Billing;

internal static class PlatformRefunds
{
    private sealed record Dismissal(string PaymentId, decimal CumulativeAmount, string Reason);

    /// <summary>Maps platform review of unresolved refund notices.</summary>
    internal static void Map(WebApplication app)
    {
        var group = app.MapGroup("/v1/platform/tenants/{tenant:guid}/companies/{company:guid}/invoices/{invoice:guid}/refund-reviews")
            .RequireAuthorization(PlatformAuth.Scheme);
        group.MapGet("", (HttpContext http, Guid tenant, Guid company, Guid invoice, CompanySession session) =>
            Review(http, tenant, company, invoice, session, null));
        group.MapPost("/dismiss", (HttpContext http, Guid tenant, Guid company, Guid invoice, CompanySession session, Dismissal input) =>
            Review(http, tenant, company, invoice, session, input));
    }

    /// <summary>Records the operator's justified decision without changing unrelated payments.</summary>
    private static async Task<IResult> Review(HttpContext http, Guid tenant, Guid company, Guid invoice,
        CompanySession session, Dismissal? input)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (tenant == Guid.Empty || company == Guid.Empty || invoice == Guid.Empty) return Results.BadRequest();
        var actor = Guid.Parse(http.User.FindFirst("sub")!.Value);
        var scope = new CompanyScope(tenant, company, actor, Ids.New());
        return await session.RunAsync<IResult>(scope, async (db, ct) =>
        {
            await TenantBilling.Lock(db, ct);
            if (!await db.Set<BillingInvoice>().AnyAsync(x => x.Id == invoice, ct)) return Results.NotFound();
            var payment = await db.Set<ApprovedPayment>().SingleOrDefaultAsync(x => x.InvoiceId == invoice, ct);
            var notices = db.Set<RefundNotice>().Where(x => x.InvoiceId == invoice);
            var dismissed = db.Set<RefundDismissal>().Where(x => x.InvoiceId == invoice);
            if (input == null)
            {
                var pending = await TenantBilling.PendingNotices(db).Where(x => x.InvoiceId == invoice)
                    .GroupBy(x => x.PaymentId).Select(g => new { PaymentId = g.Key, Total = g.Max(x => x.CumulativeAmount) })
                    .ToListAsync(ct);
                return Results.Ok(new {
                    approvedPaymentId = payment?.PaymentId,
                    pending = pending.Select(x => new { x.PaymentId, cumulativeAmount = x.Total.ToString("F2", CultureInfo.InvariantCulture) }),
                    dismissed = await dismissed.OrderByDescending(x => x.DismissedAt).ToListAsync(ct)
                });
            }
            if (string.IsNullOrWhiteSpace(input.PaymentId) || string.IsNullOrWhiteSpace(input.Reason) ||
                input.Reason.Trim().Length > 500 || input.CumulativeAmount <= 0 ||
                decimal.Round(input.CumulativeAmount, 2) != input.CumulativeAmount) return Results.UnprocessableEntity();
            var reason = input.Reason.Trim();
            var prior = await dismissed.SingleOrDefaultAsync(x => x.PaymentId == input.PaymentId &&
                x.CumulativeAmount == input.CumulativeAmount, ct);
            if (prior != null)
                return prior.AdministratorId == actor && prior.Reason == reason ? Results.NoContent() : Results.Conflict();
            var latest = await notices.Where(x => x.PaymentId == input.PaymentId)
                .MaxAsync(x => (decimal?)x.CumulativeAmount, ct);
            if (latest == null) return Results.NotFound();
            if (payment == null || payment.PaymentId == input.PaymentId || latest != input.CumulativeAmount)
                return Results.Conflict();
            await db.Database.ExecuteSqlAsync($"SELECT set_config('app.platform_actor', {actor.ToString()}, true)", ct);
            db.Add(new RefundDismissal(tenant, company, invoice, input.PaymentId, input.CumulativeAmount,
                actor, reason, DateTime.UtcNow));
            return Results.NoContent();
        }, http.RequestAborted);
    }
}
