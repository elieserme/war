using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.PurchaseReceipts;

public sealed class PurchaseReceiptValidator : Validator<PurchaseReceiptRequest>
{
    public PurchaseReceiptValidator()
    {
        RuleFor(r => r.SupplierId).Required();
        RuleFor(r => r.WarehouseId).Required();
        RuleFor(r => r.InvoiceNumber).MaxLength(20);
        RuleFor(r => r.InvoiceSeries).MaxLength(5);
        RuleFor(r => r.InvoiceKey).Pattern("[0-9]{44}", "A chave de acesso tem 44 dígitos.");
        RuleFor(r => r.FreightAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.OtherCosts).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.GeneratePayable).Required();
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.ProductId).Required();
            i.RuleFor(x => x.Description).MaxLength(255);
            i.RuleFor(x => x.Quantity).Required().DecimalMin("0", false).Digits(11, 4);
            i.RuleFor(x => x.UnitCost).Required().DecimalMin("0", true).Digits(11, 4);
            i.RuleFor(x => x.DiscountAmount).Required().DecimalMin("0", true).Digits(13, 2);
            i.RuleFor(x => x.UpdateSalePrice).Required();
            i.RuleFor(x => x.NewSalePrice).DecimalMin("0", true).Digits(13, 2);
        });
    }
}
