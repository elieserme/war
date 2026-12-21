// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class Subscription
{
    public string CompanyId { get; set; } = "";
    public Guid PlanId { get; set; }
    public string Status { get; set; } = "";
    public DateTime? TrialEndsAt { get; set; }
    public DateTime? PeriodStart { get; set; }
    public DateTime? PeriodEnd { get; set; }
    public Guid? NextPlanId { get; set; }
    public DateTime? LastPaidAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public decimal? DiscountPercent { get; set; }
    public DateTime? DiscountUntil { get; set; }

    /// <summary>The partner who referred the company, and since when (the term of the commissions counts from it)</summary>
    public Guid? PartnerId { get; set; }

    public DateTime? PartnerSince { get; set; }
}
