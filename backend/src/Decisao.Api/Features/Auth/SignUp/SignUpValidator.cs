using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.SignUp;

/// <summary>The shape of the signup; the CNPJ, the terms and the password policy are checked after it</summary>
public sealed class SignUpValidator : Validator<SignUpRequest>
{
    public SignUpValidator()
    {
        RuleFor(r => r.User).Required();
        RuleFor(r => r.Company).Required();
        When(r => r.User is not null, () =>
        {
            RuleFor(r => r.User!.Name).NotBlank().MaxLength(255);
            RuleFor(r => r.User!.Email).NotBlank().Email().MaxLength(255);
            RuleFor(r => r.User!.Password).Required();
            RuleFor(r => r.User!.Phone).MaxLength(30);
        });
        When(r => r.Company is not null, () =>
        {
            RuleFor(r => r.Company!.Cnpj).NotBlank();
            RuleFor(r => r.Company!.LegalName).NotBlank().MaxLength(255);
            RuleFor(r => r.Company!.TradeName).NotBlank().MaxLength(255);
            RuleFor(r => r.Company!.StateRegistration).MaxLength(255);
            RuleFor(r => r.Company!.Email).Email().MaxLength(255);
            RuleFor(r => r.Company!.Phone).MaxLength(30);
            When(r => r.Company!.Address is not null, () =>
            {
                RuleFor(r => r.Company!.Address!.ZipCode).MaxLength(8);
                RuleFor(r => r.Company!.Address!.Street).MaxLength(255);
                RuleFor(r => r.Company!.Address!.Number).MaxLength(255);
                RuleFor(r => r.Company!.Address!.Complement).MaxLength(255);
                RuleFor(r => r.Company!.Address!.District).MaxLength(255);
                RuleFor(r => r.Company!.Address!.City).MaxLength(255);
                RuleFor(r => r.Company!.Address!.CityIbgeCode).MaxLength(7);
                RuleFor(r => r.Company!.Address!.State).MaxLength(2);
            });
        });
    }
}
