using Decisao.Api.Common.Http;
using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Stock;

/// <summary>
/// POST /v1/stock/adjustments: newQuantity moves the difference to the current balance;
/// otherwise direction and quantity (loss and internal_use only go out, initial only in)
/// </summary>
[BodyName("adjustment")]
public sealed class AdjustmentRequest
{
    public Guid? WarehouseId { get; init; }

    /// <summary>adjustment, loss, internal_use or initial</summary>
    public string? Reason { get; init; }

    public List<AdjustmentItem?>? Items { get; init; }
}

public sealed class AdjustmentItem
{
    public Guid? ProductId { get; init; }
    public string? Direction { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? NewQuantity { get; init; }
    public decimal? UnitCost { get; init; }
    public string? Notes { get; init; }

    /// <summary>Of a product tracked by lot or serial (04 §6.3): the lots, adding to the quantity</summary>
    public List<LotInput?>? Lots { get; init; }
}

/// <summary>The id of the adjustment (the sourceId of its movements) and the movements made</summary>
public sealed record AdjustmentResponse(Guid Id, List<MovementResponse> Movements);

public sealed class AdjustmentValidator : Validator<AdjustmentRequest>
{
    public AdjustmentValidator()
    {
        RuleFor(r => r.WarehouseId).Required();
        RuleFor(r => r.Reason).Required().Pattern("adjustment|loss|internal_use|initial");
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).Must(i => i is not null).WithMessage(RuleExtensions.NullMessage).ChildRules(item =>
        {
            item.RuleFor(i => i!.ProductId).Required();
            item.RuleFor(i => i!.Direction).Pattern("in|out");
            item.RuleFor(i => i!.Quantity).DecimalMin("0", false);
            item.RuleFor(i => i!.NewQuantity).DecimalMin("0", true);
            item.RuleFor(i => i!.UnitCost).DecimalMin("0", true);
            item.RuleFor(i => i!.Notes).MaxLength(5000);
        });
    }
}
