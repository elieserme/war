using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.CostCenters;

public sealed class ListCostCenters : ListEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class ExportCostCenters : ExportEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class CountCostCenters : CountEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class CostCenterTrash : TrashEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class GetCostCenter : GetEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class CreateCostCenter : CreateEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class PutCostCenter : PutEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class DeleteCostCenter : DeleteEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class CostCenterRevisions : RevisionsEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
public sealed class RestoreCostCenter : RestoreEndpoint<CostCenterResource, CostCenter, CostCenterRequest, CostCenterResponse>;
