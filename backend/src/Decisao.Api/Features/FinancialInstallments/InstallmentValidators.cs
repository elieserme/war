using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.FinancialInstallments;

internal static class Amounts
{
    /// <summary>The principal is positive; interest, fine and discount are not negative</summary>
    public static void Check<T>(AbstractValidator<T> v, System.Linq.Expressions.Expression<Func<T, decimal?>> amount,
        System.Linq.Expressions.Expression<Func<T, decimal?>> interest, System.Linq.Expressions.Expression<Func<T, decimal?>> fine,
        System.Linq.Expressions.Expression<Func<T, decimal?>> discount)
    {
        v.RuleFor(amount).DecimalMin("0", false).Digits(13, 2);
        v.RuleFor(interest).DecimalMin("0", true).Digits(13, 2);
        v.RuleFor(fine).DecimalMin("0", true).Digits(13, 2);
        v.RuleFor(discount).DecimalMin("0", true).Digits(13, 2);
    }
}

public sealed class SettleValidator : Validator<SettleRequest>
{
    public SettleValidator()
    {
        RuleFor(r => r.AccountId).Required();
        Amounts.Check(this, r => r.Amount, r => r.Interest, r => r.Fine, r => r.Discount);
    }
}

public sealed class SettleBatchValidator : Validator<SettleBatchRequest>
{
    public SettleBatchValidator()
    {
        RuleFor(r => r.AccountId).Required();
        RuleFor(r => r.Items).Must(l => l is { Count: > 0 }).WithMessage("não deve estar vazio")
            .Must(l => l is null || l.Count <= 200).WithMessage("tamanho deve ser entre 0 e 200");
        RuleForEach(r => r.Items).Must(i => i is not null).WithMessage(RuleExtensions.NullMessage).ChildRules(item =>
        {
            item.RuleFor(i => i!.InstallmentId).Required();
            Amounts.Check(item, i => i!.Amount, i => i!.Interest, i => i!.Fine, i => i!.Discount);
        });
    }
}
