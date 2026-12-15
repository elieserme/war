using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.FinancialTransfers;

public sealed class ListFinancialTransfers : ListEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class ExportFinancialTransfers : ExportEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class CountFinancialTransfers : CountEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class FinancialTransferTrash : TrashEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class GetFinancialTransfer : GetEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class CreateFinancialTransfer : CreateEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class PutFinancialTransfer : PutEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class DeleteFinancialTransfer : DeleteEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class FinancialTransferRevisions : RevisionsEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
public sealed class RestoreFinancialTransfer : RestoreEndpoint<FinancialTransferResource, FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>;
