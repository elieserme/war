using Decisao.Api.Common.Validation;
using FastEndpoints;

namespace Decisao.Api.Features.FinancialTransfers;

public sealed class FinancialTransferValidator : Validator<FinancialTransferRequest>
{
    public FinancialTransferValidator()
    {
        RuleFor(r => r.FromAccountId).Required();
        RuleFor(r => r.ToAccountId).Required();
        RuleFor(r => r.Amount).Required().DecimalMin("0", false).Digits(13, 2);
        RuleFor(r => r.Description).MaxLength(255);
    }
}
