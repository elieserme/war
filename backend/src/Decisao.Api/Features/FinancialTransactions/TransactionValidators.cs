using Decisao.Api.Common.Validation;
using FastEndpoints;

namespace Decisao.Api.Features.FinancialTransactions;

public sealed class EntryValidator : Validator<EntryRequest>
{
    public EntryValidator()
    {
        RuleFor(r => r.AccountId).Required();
        RuleFor(r => r.Direction).Required().Pattern("credit|debit");
        RuleFor(r => r.Amount).Required().DecimalMin("0", false).Digits(13, 2);
        RuleFor(r => r.Description).NotBlank().MaxLength(255);
        RuleFor(r => r.CategoryId).Required();
    }
}

public sealed class ReverseValidator : Validator<ReverseRequest>
{
    public ReverseValidator()
    {
        RuleFor(r => r.Description).MaxLength(255);
    }
}
