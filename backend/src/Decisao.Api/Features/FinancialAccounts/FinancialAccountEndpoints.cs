using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.FinancialAccounts;

public sealed class ListFinancialAccounts : ListEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class ExportFinancialAccounts : ExportEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class CountFinancialAccounts : CountEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class FinancialAccountTrash : TrashEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class GetFinancialAccount : GetEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class CreateFinancialAccount : CreateEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class PutFinancialAccount : PutEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class DeleteFinancialAccount : DeleteEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class FinancialAccountRevisions : RevisionsEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
public sealed class RestoreFinancialAccount : RestoreEndpoint<FinancialAccountResource, FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>;
