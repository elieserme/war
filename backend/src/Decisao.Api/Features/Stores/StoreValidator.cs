using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Stores;

public sealed class StoreValidator : Validator<StoreRequest>
{
    private const string States = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

    public StoreValidator()
    {
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.OpeningHours).MaxLength(500);
        RuleFor(r => r.StateRegistration).MaxLength(30);
        RuleFor(r => r.Email).Email().MaxLength(255);
        RuleFor(r => r.Phone).MaxLength(20);
        RuleFor(r => r.ZipCode).Pattern("[0-9]{8}", "CEP deve ter 8 dígitos.");
        RuleFor(r => r.Street).MaxLength(255);
        RuleFor(r => r.Number).MaxLength(20);
        RuleFor(r => r.Complement).MaxLength(255);
        RuleFor(r => r.District).MaxLength(255);
        RuleFor(r => r.City).MaxLength(255);
        RuleFor(r => r.CityIbgeCode).Pattern("[0-9]{7}");
        RuleFor(r => r.State).Pattern(States, "UF inválida.");
    }
}
