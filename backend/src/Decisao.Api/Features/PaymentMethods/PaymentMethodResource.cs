using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.PaymentMethods;

public sealed class PaymentMethodResource : CrudResource<PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>
{
    public override string Route => "/v1/payment-methods";
    public override string Entity => "PaymentMethod";
    public override string Permission => "payment_methods";
    public override IReadOnlyList<string> Search => ["name"];

    protected override IEnumerable<ResourceField<PaymentMethod>> ListFields =>
    [
        ResourceField<PaymentMethod>.Of("name", e => e.Name),
        ResourceField<PaymentMethod>.Of("kind", e => e.Kind),
        ResourceField<PaymentMethod>.Of("financialAccountId", e => e.FinancialAccountId),
        ResourceField<PaymentMethod>.Of("feePercent", e => e.FeePercent),
        ResourceField<PaymentMethod>.Of("daysToSettle", e => e.DaysToSettle),
        ResourceField<PaymentMethod>.Of("maxInstallments", e => e.MaxInstallments),
        ResourceField<PaymentMethod>.Of("generatesReceivable", e => e.GeneratesReceivable),
        ResourceField<PaymentMethod>.Of("allowsChange", e => e.AllowsChange),
        ResourceField<PaymentMethod>.Of("availableInPos", e => e.AvailableInPos),
        ResourceField<PaymentMethod>.Of("sortOrder", e => e.SortOrder),
        ResourceField<PaymentMethod>.Of("active", e => e.Active),
    ];

    public override PaymentMethodResponse ToResponse(PaymentMethod e) => new(e.Id, e.Name, e.Kind, e.FinancialAccountId,
        e.FeePercent, e.DaysToSettle, e.MaxInstallments, e.GeneratesReceivable, e.AllowsChange, e.AvailableInPos, e.SortOrder, e.Active);

    public override void Apply(PaymentMethodRequest r, PaymentMethod e, CrudContext context)
    {
        e.Name = r.Name!;
        e.Kind = r.Kind!;
        e.FinancialAccountId = r.FinancialAccountId;
        e.FeePercent = Math.Round(r.FeePercent, 4, MidpointRounding.ToEven);
        e.DaysToSettle = r.DaysToSettle;
        e.MaxInstallments = r.MaxInstallments;
        e.GeneratesReceivable = r.GeneratesReceivable;
        e.AllowsChange = r.AllowsChange;
        e.AvailableInPos = r.AvailableInPos;
        e.SortOrder = r.SortOrder;
        e.Active = r.Active;
    }

    public override async Task Validate(CrudContext context, PaymentMethod record, PaymentMethod? existing)
    {
        if (record.FinancialAccountId is { } account && !await context.Db.Sql.Exists<Domain.Entities.FinancialAccount>($"t.id = {account}"))
        {
            throw Problem.Invalid("financialAccountId", "Conta financeira não encontrada.").ToException();
        }
    }
}
