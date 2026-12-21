using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Warehouses;

public sealed class WarehouseValidator : Validator<WarehouseRequest>
{
    public WarehouseValidator()
    {
        RuleFor(r => r.StoreId).Required();
        RuleFor(r => r.Code).NotBlank().MaxLength(20);
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
    }
}
