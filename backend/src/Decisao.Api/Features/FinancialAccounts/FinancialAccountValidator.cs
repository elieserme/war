using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.FinancialAccounts;

public sealed class FinancialAccountValidator : Validator<FinancialAccountRequest>
{
    public FinancialAccountValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Kind).Required().Pattern("cash|checking|savings|digital_wallet|card_receivables|investment");
        RuleFor(r => r.BankCode).Pattern("[0-9]{3}");
        RuleFor(r => r.BankName).MaxLength(255);
        RuleFor(r => r.Agency).MaxLength(20);
        RuleFor(r => r.AccountNumber).MaxLength(30);
        RuleFor(r => r.PixKey).MaxLength(255);
        RuleFor(r => (decimal?)r.OpeningBalance).Digits(13, 2).OverridePropertyName("openingBalance");
        RuleFor(r => r.Color).Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})");
    }
}
