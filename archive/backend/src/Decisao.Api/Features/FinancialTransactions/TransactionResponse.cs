using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.FinancialTransactions;

/// <summary>An entry of the statement of an account, with the balance after it</summary>
public sealed record TransactionResponse(
    Guid Id, DateTime CreatedAt, Guid? CreatedBy, Guid AccountId, string Direction,
    [property: Scale(2)] decimal Amount,
    DateOnly TransactionDate, string Description, Guid? CategoryId, Guid? CostCenterId, Guid? PartnerId, Guid? InstallmentId,
    [property: Scale(2)] decimal? PrincipalAmount,
    [property: Scale(2)] decimal? InterestAmount,
    [property: Scale(2)] decimal? FineAmount,
    [property: Scale(2)] decimal? DiscountAmount,
    Guid? TransferId, Guid? CashSessionId, string Kind, Guid? ReversalOf, DateTime? ReversedAt, bool Reconciled,
    [property: Scale(2)] decimal BalanceAfter)
{
    public static TransactionResponse Of(FinancialTransaction t) => new(t.Id, t.CreatedAt, t.CreatedBy, t.AccountId, t.Direction,
        t.Amount, t.TransactionDate, t.Description, t.CategoryId, t.CostCenterId, t.PartnerId, t.InstallmentId, t.PrincipalAmount,
        t.InterestAmount, t.FineAmount, t.DiscountAmount, t.TransferId, t.CashSessionId, t.Kind, t.ReversalOf, t.ReversedAt,
        t.Reconciled, t.BalanceAfter);
}

/// <summary>POST /v1/financial-transactions: an income (credit) or expense (debit) paid on the spot</summary>
[Common.Http.BodyName("entry")]
public sealed class EntryRequest
{
    public Guid? AccountId { get; init; }
    public string? Direction { get; init; }
    public decimal? Amount { get; init; }

    /// <summary>Today when not given; never in the future</summary>
    public DateOnly? TransactionDate { get; init; }

    public string? Description { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? CostCenterId { get; init; }
    public Guid? PartnerId { get; init; }
}

/// <summary>POST /v1/financial-transactions/{id}/reverse: the description of the reversal (optional)</summary>
[Common.Http.OptionalBody]
public sealed class ReverseRequest
{
    public string? Description { get; init; }
}
