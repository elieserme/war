using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Partners;

public sealed class PartnerResource : CrudResource<Partner, PartnerRequest, PartnerResponse>
{
    public override string Route => "/v1/partners";
    public override string Entity => "Partner";
    public override string Permission => "partners";
    public override bool ClientIds => true;
    public override IReadOnlyList<string> Search => ["name", "tradeName", "document", "email", "phone", "mobile"];

    protected override IEnumerable<ResourceField<Partner>> ListFields =>
    [
        ResourceField<Partner>.Of("code", e => e.Code),
        ResourceField<Partner>.Of("personType", e => e.PersonType),
        ResourceField<Partner>.Of("document", e => e.Document),
        ResourceField<Partner>.Of("name", e => e.Name),
        ResourceField<Partner>.Of("tradeName", e => e.TradeName),
        ResourceField<Partner>.Of("stateRegistration", e => e.StateRegistration),
        ResourceField<Partner>.Of("ieIndicator", e => e.IeIndicator),
        ResourceField<Partner>.Of("municipalRegistration", e => e.MunicipalRegistration),
        ResourceField<Partner>.Of("birthDate", e => e.BirthDate),
        ResourceField<Partner>.Of("email", e => e.Email),
        ResourceField<Partner>.Of("phone", e => e.Phone),
        ResourceField<Partner>.Of("mobile", e => e.Mobile),
        ResourceField<Partner>.Of("whatsapp", e => e.Whatsapp),
        ResourceField<Partner>.Of("isCustomer", e => e.IsCustomer),
        ResourceField<Partner>.Of("isSupplier", e => e.IsSupplier),
        ResourceField<Partner>.Of("creditLimit", e => e.CreditLimit),
        ResourceField<Partner>.Of("defaultPaymentTermId", e => e.DefaultPaymentTermId),
        ResourceField<Partner>.Of("notes", e => e.Notes),
        ResourceField<Partner>.Of("active", e => e.Active),
    ];

    public override IQueryable<Partner> Query(AppDbContext db) =>
        db.Partners.Include(p => p.Addresses.OrderBy(a => a.Id)).Include(p => p.Contacts.OrderBy(c => c.Id));

    public override async Task Load(Sql sql, IReadOnlyList<Partner> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Addresses, nameof(PartnerAddress.PartnerId), c => c.PartnerId, "t.id", ct);
        await sql.Children(records, e => e.Contacts, nameof(PartnerContact.PartnerId), c => c.PartnerId, "t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, Partner record, Partner? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Addresses, record.Addresses, c => c.PartnerId = record.Id, ct);
        await sql.SaveChildren(stored?.Contacts, record.Contacts, c => c.PartnerId = record.Id, ct);
    }


    /// <summary>The children by id, the default address first</summary>
    public override PartnerResponse ToResponse(Partner e) => new(e.Id, e.Code, e.PersonType, e.Document, e.Name, e.TradeName,
        e.StateRegistration, e.IeIndicator, e.MunicipalRegistration, e.BirthDate, e.Email, e.Phone, e.Mobile, e.Whatsapp,
        e.IsCustomer, e.IsSupplier, e.CreditLimit, e.DefaultPaymentTermId, e.Notes, e.Tags, e.Active,
        e.Addresses.OrderBy(a => a.Id).OrderBy(a => a.IsDefault ? 0 : 1)
            .Select(a => new PartnerAddressResponse(a.Id, a.Kind, a.ZipCode, a.Street, a.Number, a.Complement, a.District, a.City,
                a.CityIbgeCode, a.State, a.Country, a.IsDefault)).ToList(),
        e.Contacts.OrderBy(c => c.Id).Select(c => new PartnerContactResponse(c.Id, c.Name, c.Role, c.Email, c.Phone, c.Notes)).ToList());

    public override void Apply(PartnerRequest r, Partner e, CrudContext context)
    {
        e.Code = r.Code;
        e.PersonType = r.PersonType!;
        e.Document = r.Document;
        e.Name = r.Name!;
        e.TradeName = r.TradeName;
        e.StateRegistration = r.StateRegistration;
        e.IeIndicator = r.IeIndicator!;
        e.MunicipalRegistration = r.MunicipalRegistration;
        e.BirthDate = r.BirthDate;
        e.Email = r.Email;
        e.Phone = r.Phone;
        e.Mobile = r.Mobile;
        e.Whatsapp = r.Whatsapp;
        e.IsCustomer = r.IsCustomer;
        e.IsSupplier = r.IsSupplier;
        e.CreditLimit = Math.Round(r.CreditLimit, 2, MidpointRounding.ToEven);
        e.DefaultPaymentTermId = r.DefaultPaymentTermId;
        e.Notes = r.Notes;
        e.Tags = r.Tags ?? [];
        e.Active = r.Active;
        Children.Replace(e.Addresses, r.Addresses, (row, a) =>
        {
            a.Kind = row.Kind!;
            a.ZipCode = row.ZipCode;
            a.Street = row.Street!;
            a.Number = row.Number;
            a.Complement = row.Complement;
            a.District = row.District;
            a.City = row.City!;
            a.CityIbgeCode = row.CityIbgeCode;
            a.State = row.State!;
            a.Country = row.Country!;
            a.IsDefault = row.IsDefault;
        });
        Children.Replace(e.Contacts, r.Contacts, (row, c) =>
        {
            c.Name = row.Name!;
            c.Role = row.Role;
            c.Email = row.Email;
            c.Phone = row.Phone;
            c.Notes = row.Notes;
        });
    }

    public override async Task Validate(CrudContext context, Partner record, Partner? existing)
    {
        if (!record.IsCustomer && !record.IsSupplier)
        {
            throw Problem.Invalid("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.").ToException();
        }
        if (record.Document is { } document)
        {
            if (record.PersonType == "individual" && !Cnpj.IsValidCpf(document))
            {
                throw Problem.Invalid("document", "CPF inválido.").ToException();
            }
            if (record.PersonType != "individual" && !Cnpj.IsValid(document))
            {
                throw Problem.Invalid("document", "CNPJ inválido.").ToException();
            }
        }
        if (record.DefaultPaymentTermId is { } term && !await context.Db.Sql.Exists<Domain.Entities.PaymentTerm>($"t.id = {term}"))
        {
            throw Problem.Invalid("defaultPaymentTermId", "Condição de pagamento não encontrada.").ToException();
        }
        if (record.Addresses.Count(a => a.IsDefault) > 1)
        {
            throw Problem.Invalid("addresses", "Só um endereço pode ser o padrão.").ToException();
        }
    }
}
