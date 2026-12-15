using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Stores;

public sealed class ListStores : ListEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class ExportStores : ExportEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class CountStores : CountEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class StoreTrash : TrashEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class GetStore : GetEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class CreateStore : CreateEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class PutStore : PutEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class DeleteStore : DeleteEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class StoreRevisions : RevisionsEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
public sealed class RestoreStore : RestoreEndpoint<StoreResource, Store, StoreRequest, StoreResponse>;
