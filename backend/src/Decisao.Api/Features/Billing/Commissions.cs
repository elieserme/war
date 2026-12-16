using Decisao.Api.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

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
        var sql = tx.Db.Sql;
        var links = await sql.Rows($"""
            select p.id, p.commission_percent, p.commission_months, s.partner_since
            from subscription s join platform_partner p on p.id = s.partner_id
            where s.company_id = {inv.CompanyId} and p.status = 'active' limit 1
            """, r => (Id: r.GetGuid(0), CommissionPercent: r.GetDecimal(1), CommissionMonths: r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                PartnerSince: r.IsDBNull(3) ? (DateTime?)null : r.GetDateTime(3)), ct);
        if (links is not [var link])
        {
            return;
        }
        var within = link.CommissionMonths is not { } months
            || (link.PartnerSince is { } since && inv.PeriodStart < since.AddMonths(months));
        var amount = Share(paid, link.CommissionPercent);
        // One commission per paid invoice
        if (!within || amount <= 0 || await sql.Exists<PartnerCommission>($"t.invoice_id = {inv.Id} and t.amount > 0", ct))
        {
            return;
        }
        await sql.Insert(new PartnerCommission
        {
            Id = Ids.New(), PartnerId = link.Id, CompanyId = inv.CompanyId, CompanyName = inv.CompanyName, InvoiceId = inv.Id,
            Base = Math.Round(paid, 2, MidpointRounding.AwayFromZero), Percent = link.CommissionPercent, Amount = amount, CreatedAt = tx.Now,
        }, ct);
    }

    /// <summary>The share of a refund of the invoice that the partner gives back</summary>
    public static async Task TakeBack(BillingTx tx, Invoice inv, decimal refunded, CancellationToken ct = default)
    {
        var sql = tx.Db.Sql;
        var earned = await sql.FirstAll<PartnerCommission>($"t.invoice_id = {inv.Id} and t.amount > 0", ct: ct);
        if (earned is null)
        {
            return;
        }
        var left = await sql.Scalar<decimal>($"select coalesce(sum(amount), 0) from partner_commission where invoice_id = {inv.Id}", ct);
        var amount = Math.Min(Share(refunded, earned.Percent), left);
        if (amount <= 0)
        {
            return;
        }
        await sql.Insert(new PartnerCommission
        {
            Id = Ids.New(), PartnerId = earned.PartnerId, CompanyId = inv.CompanyId, CompanyName = earned.CompanyName, InvoiceId = inv.Id,
            Base = -Math.Round(refunded, 2, MidpointRounding.AwayFromZero), Percent = earned.Percent, Amount = -amount, CreatedAt = tx.Now,
        }, ct);
    }

    /// <summary>A referral code as kept: trimmed, in capitals</summary>
    public static string Normalize(string code) => code.Trim().ToUpperInvariant();

    /// <summary>
    /// Links the subscription of the new company to the active partner of the referral code;
    /// an unknown code is ignored
    /// </summary>
    public static async Task Refer(AppDbContext db, Subscription subscription, string? code, DateTime now, CancellationToken ct = default)
    {
        code = Normalize(code ?? "");
        if (code.Length == 0)
        {
            return;
        }
        var partner = await db.Sql.FirstAll<PlatformPartner>($"t.referral_code = {code} and t.status = 'active'", ct: ct);
        if (partner is null)
        {
            return;
        }
        (subscription.PartnerId, subscription.PartnerSince) = (partner.Id, now);
    }
}
