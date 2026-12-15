using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.PaymentTerms;

public sealed class ListPaymentTerms : ListEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class ExportPaymentTerms : ExportEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class CountPaymentTerms : CountEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class PaymentTermTrash : TrashEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class GetPaymentTerm : GetEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class CreatePaymentTerm : CreateEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class PutPaymentTerm : PutEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class DeletePaymentTerm : DeleteEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class PaymentTermRevisions : RevisionsEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
public sealed class RestorePaymentTerm : RestoreEndpoint<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>;
