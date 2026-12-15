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
    JsonNode? ClosingSummary,
    [property: Scale(2)] decimal LateCash,
    string? Notes)
{
    public const string EntityName = "CashSession";

    public static CashSessionResponse Of(CashSession s) => new(s.Id, s.StoreId, s.FinancialAccountId, s.OperatorId, s.Status, s.OpenedAt,
        s.OpeningAmount, s.ClosedAt, s.ClosingAmountDeclared, s.ClosingAmountExpected, s.Difference,
        s.ClosingSummary is null ? null : JsonNode.Parse(s.ClosingSummary), s.LateCash, s.Notes);
}

public sealed record MethodTotal(Guid PaymentMethodId, string Name, string Kind, [property: Scale(2)] decimal Amount);

/// <summary>expected = opening + cash sales + supplies − withdrawals</summary>
public sealed record CashSummary(Guid Id, string Status,
    [property: Scale(2)] decimal OpeningAmount,
    [property: Scale(2)] decimal CashSales,
    [property: Scale(2)] decimal Supplies,
    [property: Scale(2)] decimal Withdrawals,
    [property: Scale(2)] decimal Expected,
    List<MethodTotal> Methods)
{
    /// <summary>The devices of the operator with sales still in their queue: the closing warns about them</summary>
    public List<PendingDevice> PendingDevices { get; init; } = [];
}

public sealed record PendingDevice(Guid Id, int Number, string? Name, string Platform, int Pending, DateTime LastSeenAt);
