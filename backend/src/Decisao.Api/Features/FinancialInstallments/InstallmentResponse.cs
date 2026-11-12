using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.FinancialInstallments;

/// <summary>An installment in the agenda of receivables and payables, with what the title says of it</summary>
public sealed record InstallmentResponse(
    Guid Id, Guid TitleId, string TitleCode, string Kind, string Description, Guid? PartnerId, string? PartnerName, Guid CategoryId,
    short InstallmentNumber, short InstallmentsCount, DateOnly DueDate,
    [property: Scale(2)] decimal Amount,
    [property: Scale(2)] decimal PaidAmount,
    [property: Scale(2)] decimal Remaining,
    string Status, bool Overdue, DateOnly? PaidAt, Guid? PaymentMethodId, string SourceType, Guid? SourceId);

/// <summary>POST /v1/financial-installments/{id}/settle: amount is the principal (what is left when not given)</summary>
[Common.Http.BodyName("settle")]
public sealed class SettleRequest
{
    public Guid? AccountId { get; init; }
    public Guid? PaymentMethodId { get; init; }

    /// <summary>Today when not given; never in the future</summary>
    public DateOnly? PaidAt { get; init; }

    public decimal? Amount { get; init; }
    public decimal? Interest { get; init; }
    public decimal? Fine { get; init; }
    public decimal? Discount { get; init; }
}

public sealed class BatchItem
{
    public Guid? InstallmentId { get; init; }
    public decimal? Amount { get; init; }
    public decimal? Interest { get; init; }
    public decimal? Fine { get; init; }
    public decimal? Discount { get; init; }
}

/// <summary>POST /v1/financial-installments/settle-batch: every item in the same account, method and date; all or none</summary>
[Common.Http.BodyName("batch")]
public sealed class SettleBatchRequest
{
    public Guid? AccountId { get; init; }
    public Guid? PaymentMethodId { get; init; }
    public DateOnly? PaidAt { get; init; }
    public List<BatchItem?>? Items { get; init; }
}
