// Mirrors api/db/migrations/20261212240000_partners.sql

namespace Decisao.Api.Domain.Entities;

/// <summary>Who brings companies to the platform and earns a share of what they pay (docs/10 §3.5)</summary>
public sealed class PlatformPartner
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "other";
    public string Name { get; set; } = "";
    public string? Document { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string ReferralCode { get; set; } = "";
    public decimal CommissionPercent { get; set; }
    public int? CommissionMonths { get; set; }
    public string? PixKey { get; set; }
    public string Status { get; set; } = "active";
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>A payment of the balance of a partner, made outside (Pix, transfer)</summary>
public sealed class PartnerPayout
{
    public Guid Id { get; set; }
    public Guid PartnerId { get; set; }
    public decimal Amount { get; set; }
    public DateOnly PaidAt { get; set; }
    public string Method { get; set; } = "";
    public string? Reference { get; set; }
    public Guid? AccountId { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>The share of a partner of a paid invoice (positive) or of a refund of it (negative)</summary>
public sealed class PartnerCommission
{
    public Guid Id { get; set; }
    public Guid PartnerId { get; set; }
    public string CompanyId { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public Guid InvoiceId { get; set; }
    public decimal Base { get; set; }
    public decimal Percent { get; set; }
    public decimal Amount { get; set; }
    public Guid? PayoutId { get; set; }
    public DateTime CreatedAt { get; set; }
}
