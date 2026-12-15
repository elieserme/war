using System.Text.Json.Serialization;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Billing;

// The billing as the clients read it (docs/10 §3.3, §3.4): the values in reais as strings with
// 2 decimals, as the Go API writes them. A view with more fields (the detail of an invoice,
// a plan of the platform) extends the base one, its own fields written after.

/// <summary>A plan</summary>
public class PlanView
{
    public Guid Id { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    [Scale(2)] public decimal Price { get; init; }
    public int? MaxUsers { get; init; }
    public int? MaxStores { get; init; }

    /// <summary>Notas a month (NF-e, NFS-e and events); null: no limit</summary>
    public int? MaxFiscalDocuments { get; init; }

    public bool Active { get; init; }
    public bool Public { get; init; }
    public bool IsDefault { get; init; }
    public int SortOrder { get; init; }

    public static PlanView Of(Plan p) => Of<PlanView>(p);

    public static T Of<T>(Plan p) where T : PlanView, new() => new()
    {
        Id = p.Id, Code = p.Code, Name = p.Name, Description = p.Description, Price = p.Price, MaxUsers = p.MaxUsers,
        MaxStores = p.MaxStores, MaxFiscalDocuments = p.MaxFiscalDocuments, Active = p.Active, Public = p.Public, IsDefault = p.IsDefault, SortOrder = p.SortOrder,
    };
}

/// <summary>A plan for the operators, with how many companies are on it</summary>
public sealed class PlatformPlanView : PlanView
{
    [JsonPropertyOrder(1)] public long Companies { get; init; }
}

/// <summary>The plan of an invoice</summary>
public sealed record InvoicePlan(Guid Id, string Name);

/// <summary>An invoice</summary>
public class InvoiceView
{
    public Guid Id { get; init; }
    public long Number { get; init; }
    public string CompanyId { get; init; } = "";
    public string CompanyName { get; init; } = "";
    public InvoicePlan Plan { get; init; } = new(Guid.Empty, "");
    public DateTime PeriodStart { get; init; }
    public DateTime PeriodEnd { get; init; }
    [Scale(2)] public decimal Amount { get; init; }
    [Scale(2)] public decimal Discount { get; init; }
    [Scale(2)] public decimal CreditApplied { get; init; }
    [Scale(2)] public decimal Total { get; init; }
    [Scale(2)] public decimal Refunded { get; init; }
    [Scale(2)] public decimal Refundable { get; init; }
    [Scale(2)] public decimal? PaidAmount { get; init; }
    public string Status { get; init; } = "";
    public DateTime DueAt { get; init; }
    public DateTime? PaidAt { get; init; }
    public string? PaymentMethod { get; init; }
    public string? PaymentId { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAt { get; init; }

    /// <summary>The latest NFS-e of the invoice, issued by decisao.net (docs/11 §8)</summary>
    public InvoiceNfse? Nfse { get; set; }

    public static InvoiceView Of(Invoice i, string planName) => Of<InvoiceView>(i, planName);

    public static T Of<T>(Invoice i, string planName) where T : InvoiceView, new() => new()
    {
        Id = i.Id, Number = i.Number, CompanyId = i.CompanyId, CompanyName = i.CompanyName,
        Plan = new InvoicePlan(i.PlanId, planName), PeriodStart = i.PeriodStart, PeriodEnd = i.PeriodEnd, Amount = i.Amount,
        Discount = i.Discount, CreditApplied = i.CreditApplied, Total = i.Total, Refunded = i.Refunded,
        Refundable = Invoices.Refundable(i), PaidAmount = i.PaidAmount, Status = i.Status, DueAt = i.DueAt, PaidAt = i.PaidAt,
        PaymentMethod = i.PaymentMethod, PaymentId = i.MpPaymentId, Note = i.Note, CreatedAt = i.CreatedAt,
    };
}

/// <summary>The summary of the NFS-e of an invoice</summary>
public sealed record InvoiceNfse(Guid Id, string Status, string? Number, string Environment);

/// <summary>A refund of an invoice, with the name of the operator who made it</summary>
public sealed record RefundView(Guid Id, [property: Scale(2)] decimal Amount, string Reason, string? MercadoPagoRefundId,
    string? By, DateTime CreatedAt);

/// <summary>An invoice with its refunds</summary>
public class InvoiceDetail : InvoiceView
{
    [JsonPropertyOrder(1)] public IReadOnlyList<RefundView> Refunds { get; set; } = [];
}

/// <summary>An invoice after its payment was read from Mercado Pago, with the status there</summary>
public sealed class InvoiceConfirmation : InvoiceDetail
{
    [JsonPropertyOrder(2)] public string PaymentStatus { get; set; } = "";
}

/// <summary>What the limits of the plan count</summary>
public sealed record UsageView(long Users, long Stores, long FiscalDocuments);

/// <summary>The subscription of a company</summary>
public sealed class SubscriptionView
{
    public string Status { get; init; } = "";
    public bool ReadOnly { get; init; }
    public PlanView Plan { get; init; } = new();
    public PlanView? NextPlan { get; init; }
    public DateTime? TrialEndsAt { get; init; }
    public DateTime? PeriodStart { get; init; }
    public DateTime? PeriodEnd { get; init; }
    public DateTime? LastPaidAt { get; init; }
    public UsageView Usage { get; init; } = new(0, 0, 0);
    [Scale(2)] public decimal? DiscountPercent { get; init; }
    public DateTime? DiscountUntil { get; init; }
    [Scale(2)] public decimal Credit { get; init; }
    public InvoiceView? OpenInvoice { get; init; }
    public DateTime CreatedAt { get; init; }
}

/// <summary>The Pix of a payment: the code to copy, its QR code (PNG in base64) and its page</summary>
public sealed record PixView(string QrCode, string QrCodeBase64, string TicketUrl, DateTime? ExpiresAt);

/// <summary>A payment of Mercado Pago as the frontend shows it</summary>
public sealed record PaymentView(string Id, string Status, string StatusDetail, string PaymentMethod, PixView? Pix);

/// <summary>What the Payment Brick needs to pay an invoice, and the Pix still waiting</summary>
public sealed record CheckoutView(string PublicKey, [property: Scale(2)] decimal Amount, string PayerEmail, PaymentView? Pending);

/// <summary>A payment with the invoice as it is after it</summary>
public sealed record PaymentAnswer(PaymentView Payment, InvoiceDetail Invoice);
