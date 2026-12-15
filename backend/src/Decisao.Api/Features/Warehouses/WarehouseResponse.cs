namespace Decisao.Api.Features.Warehouses;

public sealed record WarehouseResponse(Guid Id, Guid StoreId, string Code, string Name, bool IsDefault, bool AllowSale, bool Active);
