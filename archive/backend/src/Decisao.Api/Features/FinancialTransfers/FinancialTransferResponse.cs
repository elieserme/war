using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.FinancialTransfers;

public sealed record FinancialTransferResponse(Guid Id, Guid FromAccountId, Guid ToAccountId,
    [property: Scale(2)] decimal Amount, DateOnly TransferDate, string? Description);
