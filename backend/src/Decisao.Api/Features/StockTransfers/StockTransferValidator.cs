using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.StockTransfers;

public sealed class StockTransferValidator : Validator<StockTransferRequest>
{
    public StockTransferValidator()
    {
        RuleFor(r => r.FromWarehouseId).Required();
        RuleFor(r => r.ToWarehouseId).Required();
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.ProductId).Required();
            i.RuleFor(x => x.Quantity).Required().DecimalMin("0", false).Digits(11, 4);
        });
    }
}
