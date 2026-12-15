using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.PaymentMethods;

public sealed class ListPaymentMethods : ListEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class ExportPaymentMethods : ExportEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class CountPaymentMethods : CountEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class PaymentMethodTrash : TrashEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class GetPaymentMethod : GetEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class CreatePaymentMethod : CreateEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class PutPaymentMethod : PutEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class DeletePaymentMethod : DeleteEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class PaymentMethodRevisions : RevisionsEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
public sealed class RestorePaymentMethod : RestoreEndpoint<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>;
