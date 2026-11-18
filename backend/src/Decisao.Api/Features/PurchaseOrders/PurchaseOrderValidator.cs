using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.PurchaseOrders;

public sealed class PurchaseOrderValidator : Validator<PurchaseOrderRequest>
{
    public PurchaseOrderValidator()
    {
        RuleFor(r => r.SupplierId).Required();
        RuleFor(r => r.StoreId).Required();
        RuleFor(r => r.FreightAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.OtherCosts).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.InternalNotes).MaxLength(5000);
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.ProductId).Required();
            i.RuleFor(x => x.Description).MaxLength(255);
            i.RuleFor(x => x.SupplierSku).MaxLength(60);
            i.RuleFor(x => x.Quantity).Required().DecimalMin("0", false).Digits(11, 4);
            i.RuleFor(x => x.UnitCost).Required().DecimalMin("0", true).Digits(11, 4);
            i.RuleFor(x => x.DiscountAmount).Required().DecimalMin("0", true).Digits(13, 2);
        });
    }
}

public sealed class CancelOrderValidator : Validator<CancelOrderRequest>
{
    public CancelOrderValidator()
    {
        RuleFor(r => r.Reason).NotBlank().MaxLength(1000);
    }
}
