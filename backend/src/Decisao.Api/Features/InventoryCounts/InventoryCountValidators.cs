using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.InventoryCounts;

public sealed class InventoryCountValidator : Validator<InventoryCountRequest>
{
    public InventoryCountValidator()
    {
        RuleFor(r => r.WarehouseId).Required();
        RuleFor(r => r.Scope).Required().Pattern("full|category|selected");
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.Items).Must(l => l is null || l.Count <= 20000).WithMessage("tamanho deve ser entre 0 e 20000");
        RuleForEach(r => r.Items).ChildRules(i => i.RuleFor(x => x.ProductId).Required());
    }
}

public sealed class CountsValidator : Validator<CountsRequest>
{
    public CountsValidator()
    {
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio");
        RuleForEach(r => r.Items).Must(i => i is not null).WithMessage(RuleExtensions.NullMessage).ChildRules(line =>
        {
            line.RuleFor(l => l!.ProductId).Required();
            line.RuleFor(l => l!.CountedQuantity).Required().DecimalMin("0", true);
        });
    }
}
