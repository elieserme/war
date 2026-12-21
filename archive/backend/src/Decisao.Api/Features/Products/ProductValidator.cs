using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Products;

public sealed class ProductValidator : Validator<ProductRequest>
{
    public ProductValidator()
    {
        RuleFor(r => r.Kind).Required().Pattern("product|service");
        RuleFor(r => r.Sku).NotBlank().MaxLength(60);
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Description).MaxLength(5000);
        RuleFor(r => r.UnitId).Required();
        RuleFor(r => r.CostPrice).DecimalMin("0", true).Digits(11, 4);
        RuleFor(r => (decimal?)r.SalePrice).DecimalMin("0", true).Digits(13, 2).OverridePropertyName("salePrice");
        RuleFor(r => r.PromoPrice).DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.MarkupPercent).Digits(3, 4);
        RuleFor(r => (decimal?)r.MinStock).DecimalMin("0", true).Digits(11, 4).OverridePropertyName("minStock");
        RuleFor(r => r.MaxStock).DecimalMin("0", true).Digits(11, 4);
        RuleFor(r => r.WeightKg).DecimalMin("0", true).Digits(11, 4);
        RuleFor(r => r.WidthCm).DecimalMin("0", true).Digits(8, 2);
        RuleFor(r => r.HeightCm).DecimalMin("0", true).Digits(8, 2);
        RuleFor(r => r.DepthCm).DecimalMin("0", true).Digits(8, 2);
        RuleFor(r => r.Location).MaxLength(100);
        RuleFor(r => r.Tracking).Required().Pattern("none|serial|lot");
        RuleFor(r => r.Ncm).Pattern("[0-9]{8}");
        RuleFor(r => r.Cest).Pattern("[0-9]{7}");
        RuleFor(r => r.CfopDefault).Pattern("[0-9]{4}");
        RuleFor(r => (short?)r.Origin).AtLeast((short)0).AtMost((short)8).OverridePropertyName("origin");
        RuleFor(r => r.CstCsosn).MaxLength(4);
        RuleFor(r => r.ServiceCode).MaxLength(10);
        RuleFor(r => r.WarrantyDays).AtLeast(0);
        RuleFor(r => r).Custom((r, context) =>
        {
            var tags = r.Tags ?? [];
            for (var i = 0; i < tags.Count; i++)
            {
                var at = $"tags[{i}].<list element>";
                if (string.IsNullOrWhiteSpace(tags[i]))
                {
                    context.AddFailure(at, RuleExtensions.BlankMessage);
                }
                if ((tags[i]?.Length ?? 0) > 50)
                {
                    context.AddFailure(at, "tamanho deve ser entre 0 e 50");
                }
            }
        });
    }
}
