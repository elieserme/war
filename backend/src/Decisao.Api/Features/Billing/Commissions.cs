using Decisao.Api.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

/// <summary>
/// The commissions of the partners (docs/10 §3.5). A paid invoice of a company linked to a
/// partner earns the partner what was paid × its commission_percent, while the partner is active
/// and the invoice's period starts within commission_months of the link (empty: always). A
/// refund takes back the same share of what it gives back, never more than the invoice earned.
/// The commissions without a payout are the partner's balance.
/// </summary>
public static class Commissions
{
    private static decimal Share(decimal amount, decimal percent) => Math.Round(amount * percent / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>The partner's share of a paid invoice, in the transaction of the payment</summary>
    public static async Task Earn(BillingTx tx, Invoice inv, decimal paid, CancellationToken ct = default)
    {
        if (paid <= 0)
        {
            return;
        }
        var link = await (from s in tx.Db.Subscriptions
            join p in tx.Db.PlatformPartners on s.PartnerId equals p.Id
            where s.CompanyId == inv.CompanyId && p.Status == "active"
            select new { p.Id, p.CommissionPercent, p.CommissionMonths, s.PartnerSince }).FirstOrDefaultAsync(ct);
        if (link is null)
        {
            return;
        }
        var within = link.CommissionMonths is not { } months
            || (link.PartnerSince is { } since && inv.PeriodStart < since.AddMonths(months));
        var amount = Share(paid, link.CommissionPercent);
        // One commission per paid invoice
        if (!within || amount <= 0 || await tx.Db.PartnerCommissions.AnyAsync(c => c.InvoiceId == inv.Id && c.Amount > 0, ct))
        {
            return;
        }
        tx.Db.PartnerCommissions.Add(new PartnerCommission
        {
            Id = Ids.New(), PartnerId = link.Id, CompanyId = inv.CompanyId, CompanyName = inv.CompanyName, InvoiceId = inv.Id,
            Base = Math.Round(paid, 2, MidpointRounding.AwayFromZero), Percent = link.CommissionPercent, Amount = amount, CreatedAt = tx.Now,
        });
        await tx.Db.SaveChangesAsync(ct);
    }

    /// <summary>The share of a refund of the invoice that the partner gives back</summary>
    public static async Task TakeBack(BillingTx tx, Invoice inv, decimal refunded, CancellationToken ct = default)
    {
        var earned = await tx.Db.PartnerCommissions.AsNoTracking().FirstOrDefaultAsync(c => c.InvoiceId == inv.Id && c.Amount > 0, ct);
        if (earned is null)
        {
            return;
        }
        var left = await tx.Db.PartnerCommissions.Where(c => c.InvoiceId == inv.Id).SumAsync(c => c.Amount, ct);
        var amount = Math.Min(Share(refunded, earned.Percent), left);
        if (amount <= 0)
        {
            return;
        }
        tx.Db.PartnerCommissions.Add(new PartnerCommission
        {
            Id = Ids.New(), PartnerId = earned.PartnerId, CompanyId = inv.CompanyId, CompanyName = earned.CompanyName, InvoiceId = inv.Id,
            Base = -Math.Round(refunded, 2, MidpointRounding.AwayFromZero), Percent = earned.Percent, Amount = -amount, CreatedAt = tx.Now,
        });
        await tx.Db.SaveChangesAsync(ct);
    }

    /// <summary>A referral code as kept: trimmed, in capitals</summary>
    public static string Normalize(string code) => code.Trim().ToUpperInvariant();

    /// <summary>
    /// Links the new company to the active partner of the referral code; an unknown code is
    /// ignored
    /// </summary>
    public static async Task Refer(AppDbContext db, string company, string? code, DateTime now, CancellationToken ct = default)
    {
        code = Normalize(code ?? "");
        if (code.Length == 0)
        {
            return;
        }
        var partner = await db.PlatformPartners.Where(p => p.ReferralCode == code && p.Status == "active").Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(ct);
        var subscription = db.Subscriptions.Local.FirstOrDefault(s => s.CompanyId == company)
            ?? await db.Subscriptions.FirstOrDefaultAsync(s => s.CompanyId == company, ct);
        if (partner is null || subscription is null)
        {
            return;
        }
        (subscription.PartnerId, subscription.PartnerSince) = (partner, now);
    }
}
