using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.FinancialTransfers;

/// <summary>A transfer between accounts; it is not changed: delete it (which reverses both sides) and make another</summary>
[BodyName("entity")]
public sealed class FinancialTransferRequest : IHasId
{
    public Guid? Id { get; init; }
    public Guid? FromAccountId { get; init; }
    public Guid? ToAccountId { get; init; }
    public decimal? Amount { get; init; }

    /// <summary>Today when not given; never in the future</summary>
    public DateOnly? TransferDate { get; init; }

    public string? Description { get; init; }
}
