using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.PaymentMethods;

public sealed class PaymentMethodValidator : Validator<PaymentMethodRequest>
{
    public PaymentMethodValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Kind).Required()
            .Pattern("cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other");
        RuleFor(r => (decimal?)r.FeePercent).DecimalMin("0", true).DecimalMax("100", true).Digits(3, 4).OverridePropertyName("feePercent");
        RuleFor(r => (int?)r.DaysToSettle).AtLeast(0).AtMost(365).OverridePropertyName("daysToSettle");
        RuleFor(r => (short?)r.MaxInstallments).AtLeast((short)1).AtMost((short)48).OverridePropertyName("maxInstallments");
    }
}
