using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Features.Finance;

public sealed record SettleInstallmentRequest(
    [property: Required] Guid? AccountId,
    decimal? Amount,
    decimal InterestAmount = 0m,
    decimal FineAmount = 0m,
    decimal DiscountAmount = 0m,
    decimal FeeAmount = 0m,
    DateOnly? PaidAt = null,
    Guid? PaymentMethodId = null,
    string? Notes = null);

public sealed record SettleBatchRequest(
    [property: Required] Guid[] InstallmentIds,
    [property: Required] Guid? AccountId,
    DateOnly? PaidAt = null,
    Guid? PaymentMethodId = null);

public sealed record CreateTransactionRequest(
    [property: Required] Guid? AccountId,
    [property: Required] string Direction,
    [property: Required] decimal? Amount,
    [property: Required, StringLength(255)] string Description,
    DateOnly? TransactionDate = null,
    Guid? CategoryId = null,
    Guid? CostCenterId = null,
    Guid? PartnerId = null);

public sealed record FinancialInstallmentResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("titleId")] Guid TitleId,
    [property: JsonPropertyName("titleCode")] string TitleCode,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("partnerName")] string? PartnerName,
    [property: JsonPropertyName("categoryId")] Guid CategoryId,
    [property: JsonPropertyName("installmentNumber")] short InstallmentNumber,
    [property: JsonPropertyName("installmentsCount")] short InstallmentsCount,
    [property: JsonPropertyName("dueDate")] string DueDate,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("paidAmount")] string PaidAmount,
    [property: JsonPropertyName("creditedAmount")] string CreditedAmount,
    [property: JsonPropertyName("remaining")] string Remaining,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("overdue")] bool Overdue,
    [property: JsonPropertyName("paidAt")] string? PaidAt,
    [property: JsonPropertyName("paymentMethodId")] Guid? PaymentMethodId,
    [property: JsonPropertyName("sourceType")] string SourceType,
    [property: JsonPropertyName("sourceId")] Guid? SourceId);

public sealed record FinancialTransactionResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("accountId")] Guid AccountId,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("amount")] string Amount,
    [property: JsonPropertyName("balanceAfter")] string BalanceAfter,
    [property: JsonPropertyName("transactionDate")] string TransactionDate,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("categoryId")] Guid? CategoryId,
    [property: JsonPropertyName("costCenterId")] Guid? CostCenterId,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("installmentId")] Guid? InstallmentId,
    [property: JsonPropertyName("principalAmount")] string? PrincipalAmount,
    [property: JsonPropertyName("interestAmount")] string? InterestAmount,
    [property: JsonPropertyName("fineAmount")] string? FineAmount,
    [property: JsonPropertyName("discountAmount")] string? DiscountAmount,
    [property: JsonPropertyName("transferId")] Guid? TransferId,
    [property: JsonPropertyName("cashSessionId")] Guid? CashSessionId,
    [property: JsonPropertyName("reversalOf")] Guid? ReversalOf,
    [property: JsonPropertyName("reversedAt")] string? ReversedAt,
    [property: JsonPropertyName("reconciled")] bool Reconciled,
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("createdBy")] Guid? CreatedBy);

public sealed record AccountStatementResponse(
    [property: JsonPropertyName("accountId")] Guid AccountId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("dateFrom")] string DateFrom,
    [property: JsonPropertyName("dateTo")] string DateTo,
    [property: JsonPropertyName("openingBalance")] string OpeningBalance,
    [property: JsonPropertyName("credits")] string Credits,
    [property: JsonPropertyName("debits")] string Debits,
    [property: JsonPropertyName("closingBalance")] string ClosingBalance,
    [property: JsonPropertyName("transactions")] FinancialTransactionResponse[] Transactions);

public sealed record SettleBatchResponse(
    [property: JsonPropertyName("settled")] int Settled,
    [property: JsonPropertyName("totalAmount")] string TotalAmount);
