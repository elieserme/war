using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.StockTransfers;

public sealed record StockTransferItemResponse(Guid Id, Guid ProductId, [property: Scale(4)] decimal Quantity, IReadOnlyList<Stock.LotView> Lots);

public sealed record StockTransferResponse(Guid Id, long Number, string Code, Guid FromWarehouseId, Guid ToWarehouseId, string Status,
    DateTime? CompletedAt, string? Notes, IReadOnlyList<StockTransferItemResponse> Items);
