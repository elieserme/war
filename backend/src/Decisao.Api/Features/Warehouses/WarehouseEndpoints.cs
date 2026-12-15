using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Warehouses;

public sealed class ListWarehouses : ListEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class ExportWarehouses : ExportEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class CountWarehouses : CountEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class WarehouseTrash : TrashEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class GetWarehouse : GetEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class CreateWarehouse : CreateEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class PutWarehouse : PutEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class DeleteWarehouse : DeleteEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class WarehouseRevisions : RevisionsEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
public sealed class RestoreWarehouse : RestoreEndpoint<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>;
