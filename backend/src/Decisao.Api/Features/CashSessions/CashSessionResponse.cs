using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.CashSessions;

/// <summary>A cash session: closingSummary is the totals of the sales by payment method; difference is declared − expected</summary>
public sealed record CashSessionResponse(Guid Id, Guid StoreId, Guid FinancialAccountId, Guid OperatorId, string Status, DateTime OpenedAt,
    [property: Scale(2)] decimal OpeningAmount,
    DateTime? ClosedAt,
    [property: Scale(2)] decimal? ClosingAmountDeclared,
    [property: Scale(2)] decimal? ClosingAmountExpected,
    [property: Scale(2)] decimal? Difference,
    JsonNode? ClosingSummary, string? Notes)
{
    public const string EntityName = "CashSession";

    public static CashSessionResponse Of(CashSession s) => new(s.Id, s.StoreId, s.FinancialAccountId, s.OperatorId, s.Status, s.OpenedAt,
        s.OpeningAmount, s.ClosedAt, s.ClosingAmountDeclared, s.ClosingAmountExpected, s.Difference,
        s.ClosingSummary is null ? null : JsonNode.Parse(s.ClosingSummary), s.Notes);
}

public sealed record MethodTotal(Guid PaymentMethodId, string Name, string Kind, [property: Scale(2)] decimal Amount);

/// <summary>expected = opening + cash sales + supplies − withdrawals</summary>
public sealed record CashSummary(Guid Id, string Status,
    [property: Scale(2)] decimal OpeningAmount,
    [property: Scale(2)] decimal CashSales,
    [property: Scale(2)] decimal Supplies,
    [property: Scale(2)] decimal Withdrawals,
    [property: Scale(2)] decimal Expected,
    List<MethodTotal> Methods);
