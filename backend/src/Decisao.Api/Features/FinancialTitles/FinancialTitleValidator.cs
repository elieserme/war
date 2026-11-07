using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.FinancialTitles;

public sealed class FinancialTitleValidator : Validator<FinancialTitleRequest>
{
    public FinancialTitleValidator()
    {
        RuleFor(r => r.Kind).Required().Pattern("receivable|payable");
        RuleFor(r => r.Description).NotBlank().MaxLength(255);
        RuleFor(r => r.CategoryId).Required();
        RuleFor(r => r.TotalAmount).Required().DecimalMin("0", false).Digits(13, 2);
        RuleFor(r => r.DocumentNumber).MaxLength(60);
        RuleFor(r => r.Notes).MaxLength(5000);
        RuleFor(r => r.Installments).Must(l => l is null || l.Count <= 48).WithMessage("tamanho deve ser entre 0 e 48");
        RuleForEach(r => r.Installments).ChildRules(i =>
        {
            i.RuleFor(x => x.DueDate).Required();
            i.RuleFor(x => x.Amount).Required().DecimalMin("0", false).Digits(13, 2);
            i.RuleFor(x => x.BarCode).MaxLength(100);
            i.RuleFor(x => x.PixCopyPaste).MaxLength(1000);
        });
    }
}
