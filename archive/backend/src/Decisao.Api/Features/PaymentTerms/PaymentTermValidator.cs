using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.PaymentTerms;

public sealed class PaymentTermValidator : Validator<PaymentTermRequest>
{
    public PaymentTermValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Installments).Must(l => l is { Count: > 0 }).WithMessage(RuleExtensions.EmptyMessage);
        RuleFor(r => r.Installments).Must(l => l is null || l.Count <= 48).WithMessage("tamanho deve ser entre 0 e 48");
        // The rules of each installment, as Bean Validation checks the items of the list
        RuleFor(r => r).Custom((r, context) =>
        {
            var list = TermInstallment.Of(r.Installments);
            for (var i = 0; i < list.Count; i++)
            {
                var (days, percent) = (list[i].Days, list[i].Percent);
                var dayField = $"installments[{i}].days";
                var percentField = $"installments[{i}].percent";
                if (days is null)
                {
                    context.AddFailure(dayField, RuleExtensions.NullMessage);
                }
                else if (days < 0)
                {
                    context.AddFailure(dayField, "deve ser maior que ou igual à 0");
                }
                else if (days > 3650)
                {
                    context.AddFailure(dayField, "deve ser menor que ou igual à 3650");
                }
                if (percent is not { } p)
                {
                    context.AddFailure(percentField, RuleExtensions.NullMessage);
                    continue;
                }
                if (p <= 0)
                {
                    context.AddFailure(percentField, "deve ser maior que 0");
                }
                if (p > 100)
                {
                    context.AddFailure(percentField, "deve ser menor que ou igual à 100");
                }
                if (!RuleExtensions.FitsDigits(p, 3, 4))
                {
                    context.AddFailure(percentField, "valor numérico fora do limite (<3 dígitos>.<4 dígitos> esperados)");
                }
            }
        });
    }
}
