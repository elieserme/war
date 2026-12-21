using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Units;

public sealed class ListUnits : ListEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class ExportUnits : ExportEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class CountUnits : CountEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class UnitTrash : TrashEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class GetUnit : GetEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class CreateUnit : CreateEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class PutUnit : PutEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class DeleteUnit : DeleteEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class UnitRevisions : RevisionsEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
public sealed class RestoreUnit : RestoreEndpoint<UnitResource, Unit, UnitRequest, UnitResponse>;
