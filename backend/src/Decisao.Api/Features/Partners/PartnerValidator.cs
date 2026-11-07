using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Partners;

public sealed class PartnerValidator : Validator<PartnerRequest>
{
    private const string States = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

    public PartnerValidator()
    {
        RuleFor(r => r.Code).MaxLength(50);
        RuleFor(r => r.PersonType).Required().Pattern("individual|company");
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.TradeName).MaxLength(255);
        RuleFor(r => r.StateRegistration).MaxLength(30);
        RuleFor(r => r.IeIndicator).Required().Pattern("contributor|exempt|non_contributor");
        RuleFor(r => r.MunicipalRegistration).MaxLength(30);
        RuleFor(r => r.BirthDate).Past();
        RuleFor(r => r.Email).Email().MaxLength(255);
        RuleFor(r => r.Phone).MaxLength(20);
        RuleFor(r => r.Mobile).MaxLength(20);
        RuleFor(r => r.Whatsapp).MaxLength(20);
        RuleFor(r => (decimal?)r.CreditLimit).DecimalMin("0", true).Digits(13, 2).OverridePropertyName("creditLimit");
        RuleFor(r => r.Notes).MaxLength(5000);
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
        RuleFor(r => r.Addresses).Must(l => l is null || l.Count <= 50).WithMessage("tamanho deve ser entre 0 e 50");
        RuleFor(r => r.Contacts).Must(l => l is null || l.Count <= 50).WithMessage("tamanho deve ser entre 0 e 50");
        RuleForEach(r => r.Addresses).ChildRules(a =>
        {
            a.RuleFor(x => x.Kind).Required().Pattern("main|billing|shipping|other");
            a.RuleFor(x => x.ZipCode).Pattern("[0-9]{8}", "CEP deve ter 8 dígitos.");
            a.RuleFor(x => x.Street).NotBlank().MaxLength(255);
            a.RuleFor(x => x.Number).MaxLength(20);
            a.RuleFor(x => x.Complement).MaxLength(255);
            a.RuleFor(x => x.District).MaxLength(255);
            a.RuleFor(x => x.City).NotBlank().MaxLength(255);
            a.RuleFor(x => x.CityIbgeCode).Pattern("[0-9]{7}");
            a.RuleFor(x => x.State).Required().Pattern(States, "UF inválida.");
            a.RuleFor(x => x.Country).Required().Pattern("[A-Z]{2}");
        });
        RuleForEach(r => r.Contacts).ChildRules(c =>
        {
            c.RuleFor(x => x.Name).NotBlank().MaxLength(255);
            c.RuleFor(x => x.Role).MaxLength(255);
            c.RuleFor(x => x.Email).Email().MaxLength(255);
            c.RuleFor(x => x.Phone).MaxLength(20);
            c.RuleFor(x => x.Notes).MaxLength(5000);
        });
    }
}
