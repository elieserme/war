using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.FinancialTitles;

/// <summary>An installment of a title: remaining is what is left of the principal; overdue is computed</summary>
public sealed record FinancialInstallmentResponse(
    Guid Id, short InstallmentNumber, short InstallmentsCount, DateOnly DueDate,
    [property: Scale(2)] decimal Amount,
    [property: Scale(2)] decimal PaidAmount,
    [property: Scale(2)] decimal InterestAmount,
    [property: Scale(2)] decimal FineAmount,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal FeeAmount,
    string Status, Guid? PaymentMethodId, DateOnly? PaidAt, string? BarCode, string? PixCopyPaste,
    [property: Scale(2)] decimal Remaining,
    bool Overdue);

/// <summary>A title: status (open, partial, paid or cancelled) follows the installments; sourceType is manual or the document that made it</summary>
public sealed record FinancialTitleResponse(
    Guid Id, long Number, string Code, string Kind, Guid? PartnerId, string Description, Guid CategoryId, Guid? CostCenterId,
    Guid? StoreId, DateOnly IssueDate, DateOnly CompetenceDate,
    [property: Scale(2)] decimal TotalAmount,
    [property: Scale(2)] decimal PaidAmount,
    string Status, string? DocumentNumber, string SourceType, Guid? SourceId, string? Notes, DateTime? CancelledAt,
    string? CancelReason, IReadOnlyList<FinancialInstallmentResponse> Installments);

/// <summary>POST /v1/financial-titles/{id}/cancel</summary>
[Common.Http.BodyName("cancel")]
public sealed class CancelTitleRequest
{
    public string? Reason { get; init; }
}
