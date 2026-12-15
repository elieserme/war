using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.SalesOrders;

public sealed class SalesOrderValidator : Validator<SalesOrderRequest>
{
    public SalesOrderValidator()
    {
        RuleFor(r => r.Channel).Required().Pattern("counter|pos|mobile|phone|online|field|desktop");
        RuleFor(r => r.Status).Pattern("draft|quote|confirmed|completed|cancelled|expired");
        RuleFor(r => r.CustomerName).MaxLength(255);
        RuleFor(r => r.CustomerDocument).Pattern("[0-9]{11}|[0-9]{14}", "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.");
        RuleFor(r => r.StoreId).Required();
        RuleFor(r => r.DiscountPercent).Percent();
        RuleFor(r => r.GeneralDiscountAmount).DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.FreightAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.OtherAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.InternalNotes).MaxLength(5000);
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.ProductId).Required();
            i.RuleFor(x => x.Description).MaxLength(255);
            i.RuleFor(x => x.Quantity).Required().DecimalMin("0", false).Digits(11, 4);
            i.RuleFor(x => x.UnitPrice).DecimalMin("0", true).Digits(13, 2);
            i.RuleFor(x => x.DiscountPercent).Percent();
            i.RuleFor(x => x.DiscountAmount).DecimalMin("0", true).Digits(13, 2);
            i.RuleFor(x => x.CommissionPercent).Percent();
            i.RuleFor(x => x.Notes).MaxLength(5000);
        });
        RuleFor(r => r.Payments).Must(l => l is null || l.Count <= 20).WithMessage("tamanho deve ser entre 0 e 20");
        RuleForEach(r => r.Payments).SetValidator(new SalesPaymentValidator());
    }
}

public sealed class SalesPaymentValidator : AbstractValidator<SalesOrderPaymentRequest>
{
    public SalesPaymentValidator()
    {
        RuleFor(x => x.PaymentMethodId).Required();
        RuleFor(x => x.Amount).Required().DecimalMin("0", false).Digits(13, 2);
        RuleFor(x => x.Installments).Required().AtLeast(1).AtMost(48);
        RuleFor(x => x.ReceivedAmount).DecimalMin("0", true).Digits(13, 2);
        RuleFor(x => x.AuthorizationCode).MaxLength(60);
        RuleFor(x => x.CardBrand).MaxLength(30);
        RuleFor(x => x.PixTxid).MaxLength(100);
        RuleFor(x => x.Notes).MaxLength(1000);
    }
}

public sealed class CompleteValidator : AbstractValidator<CompleteRequest>
{
    public CompleteValidator()
    {
        RuleFor(r => r.Payments).Required().Must(l => l is null || l.Count <= 20).WithMessage("tamanho deve ser entre 0 e 20");
        RuleForEach(r => r.Payments).SetValidator(new SalesPaymentValidator());
    }
}

public sealed class CancelSaleValidator : Validator<CancelSaleRequest>
{
    public CancelSaleValidator()
    {
        RuleFor(r => r.Reason).NotBlank().MaxLength(1000);
    }
}

internal static class PercentRules
{
    public static IRuleBuilderOptions<T, decimal?> Percent<T>(this IRuleBuilder<T, decimal?> rule) =>
        rule.DecimalMin("0", true).DecimalMax("100", true).Digits(3, 4);
}
