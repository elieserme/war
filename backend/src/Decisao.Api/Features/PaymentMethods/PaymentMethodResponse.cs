using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.PaymentMethods;

public sealed record PaymentMethodResponse(Guid Id, string Name, string Kind, Guid? FinancialAccountId,
    [property: Scale(4)] decimal FeePercent, int DaysToSettle, short MaxInstallments, bool GeneratesReceivable,
    bool AllowsChange, bool AvailableInPos, int SortOrder, bool Active);
