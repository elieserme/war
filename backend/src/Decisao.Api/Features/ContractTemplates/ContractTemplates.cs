using System.Globalization;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.ContractTemplates;

// The contract of the sale and the contract of the provision of services of the service order
// (04 §8.1). Each company may personalize the text of each one (a contract_template of the kind
// sale or service_order, one per kind, contract_templates.*); without one, the text of the
// platform (ContractDefaults) is used. The text takes fields, as {{cliente.nome}}, filled by
// the API with the data of the document when it is printed (GET /v1/sales-orders/{id}/print and
// GET /v1/service-orders/{id}/print answer contract, the name and the text filled), so the
// contract comes out personalized and every client prints the same.
//
// The text is plain: a line that starts with "# " is a title, **x** is bold and an empty line
// ends a paragraph. A field unknown to its kind is refused when the text is saved; one without
// a value in the document is filled with a line to be completed by hand.

[BodyName("entity")]
public sealed class ContractTemplateRequest : IHasId
{
    public Guid? Id { get; init; }

    /// <summary>sale or service_order: one of each per company</summary>
    public string? Kind { get; init; }

    /// <summary>The title of the contract (printed above it)</summary>
    public string? Name { get; init; }

    /// <summary>The text, with the fields of its kind ({{cliente.nome}}...)</summary>
    public string? Body { get; init; }
}

public sealed record ContractTemplateResponse(Guid Id, string Kind, string Name, string Body);

public sealed class ContractTemplateValidator : Validator<ContractTemplateRequest>
{
    public ContractTemplateValidator()
    {
        RuleFor(r => r.Kind).Required().Pattern("sale|service_order");
        RuleFor(r => r.Name).NotBlank().MaxLength(255);
        RuleFor(r => r.Body).NotBlank().MaxLength(ContractTemplates.MaxBody);
    }
}

/// <summary>The contract of a printed document: the name and the text filled</summary>
public sealed record PrintContract(string Kind, string Name, string Body);

public static partial class ContractTemplates
{
    public const string Sale = "sale";
    public const string ServiceOrder = "service_order";

    /// <summary>The text of a contract, at most</summary>
    public const int MaxBody = 50000;

    /// <summary>What a field without a value prints</summary>
    public const string Blank = "________________";

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")]
    private static partial Regex Field();

    public static IEnumerable<ContractField> FieldsOf(string kind) => ContractDefaults.Fields.Where(f => f.Kind is null || f.Kind == kind);

    /// <summary>The fields of the text the kind does not have, as written</summary>
    public static List<string> Unknown(string kind, string body)
    {
        var known = FieldsOf(kind).Select(f => f.Key).ToHashSet();
        var unknown = new List<string>();
        foreach (Match match in Field().Matches(body))
        {
            if (!known.Contains(match.Groups[1].Value.ToLowerInvariant()) && !unknown.Contains(match.Value))
            {
                unknown.Add(match.Value);
            }
        }
        return unknown;
    }

    /// <summary>The text with each field replaced by its value; a field without one, by Blank</summary>
    public static string Render(string body, IReadOnlyDictionary<string, string> values) => Field().Replace(body, match =>
        values.TryGetValue(match.Groups[1].Value.ToLowerInvariant(), out var value) && value.Trim().Length > 0 ? value.Trim() : Blank);

    /// <summary>The contract of the kind the company uses (its own, or the default), filled with the values: what the print answers</summary>
    public static async Task<PrintContract> Filled(AppDbContext db, string kind, IReadOnlyDictionary<string, string> values,
        CancellationToken ct)
    {
        var own = await db.ContractTemplates.AsNoTracking().Where(t => t.Kind == kind).Select(t => new { t.Name, t.Body })
            .FirstOrDefaultAsync(ct);
        var standard = ContractDefaults.All.First(d => d.Kind == kind);
        return new PrintContract(kind, own?.Name ?? standard.Name, Render(own?.Body ?? standard.Body, values));
    }

    // The values of the fields the documents share: the company, the store, the customer and the
    // date of the print. The sale and the order add their own.

    private static readonly string[] Months = ["janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto",
        "setembro", "outubro", "novembro", "dezembro"];

    /// <summary>dd/mm/aaaa of a date; empty without one</summary>
    public static string Day(DateOnly? day) => day?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

    /// <summary>dd/mm/aaaa of an instant, in São Paulo</summary>
    public static string Day(DateTime? at) => at is { } t ? Clock.Local(t).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "";

    /// <summary>dd/mm/aaaa hh:mm of an instant, in São Paulo</summary>
    public static string Moment(DateTime? at) =>
        at is { } t ? Clock.Local(t).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "";

    public static string Money(decimal d) => Billing.Invoices.Brl(d);

    /// <summary>"CPF 123.456.789-09" or "CNPJ 12.345.678/0001-95"; empty without one</summary>
    public static string Document(string? document) => (document ??= "").Length switch
    {
        11 => $"CPF {document[..3]}.{document[3..6]}.{document[6..9]}-{document[9..]}",
        14 => $"CNPJ {document[..2]}.{document[2..5]}.{document[5..8]}/{document[8..12]}-{document[12..]}",
        _ => document,
    };

    /// <summary>(11) 98765-4321 for the 10 or 11 digits of a phone of Brazil, else as stored</summary>
    public static string Phone(string? phone) => (phone = (phone ?? "").Trim()).Length switch
    {
        10 => $"({phone[..2]}) {phone[2..6]}-{phone[6..]}",
        11 => $"({phone[..2]}) {phone[2..7]}-{phone[7..]}",
        _ => phone,
    };

    private static string Text(string? s) => (s ?? "").Trim();

    /// <summary>"Rua X, 10, apto 2 — Bairro — Cidade/UF"</summary>
    public static string Address(string? street, string? number, string? complement, string? district, string? city, string? state)
    {
        var parts = new List<string>();
        var line = Text(street);
        if (line.Length > 0 && Text(number).Length > 0)
        {
            line += ", " + Text(number);
        }
        if (line.Length > 0 && Text(complement).Length > 0)
        {
            line += ", " + Text(complement);
        }
        if (line.Length > 0)
        {
            parts.Add(line);
        }
        if (Text(district).Length > 0)
        {
            parts.Add(Text(district));
        }
        if (City(city, state) is { Length: > 0 } place)
        {
            parts.Add(place);
        }
        return string.Join(" — ", parts);
    }

    /// <summary>"Cidade/UF"</summary>
    public static string City(string? city, string? state) =>
        Text(city).Length > 0 && Text(state).Length > 0 ? Text(city) + "/" + Text(state) : Text(city);

    /// <summary>
    /// data and data_extenso, the empresa.* fields, loja.nome and the cliente.* fields of the
    /// partner (its register and its main address: the default one, else the first)
    /// </summary>
    public static async Task<Dictionary<string, string>> Values(AppDbContext db, Guid? store, Guid? partner, CancellationToken ct)
    {
        var values = new Dictionary<string, string>();
        var day = Clock.Local(Clock.Now());
        values["data"] = day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        values["data_extenso"] = $"{day.Day} de {Months[day.Month - 1]} de {day.Year}";
        var company = db.CurrentTenantId;
        if (await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == company, ct) is { } c)
        {
            values["empresa.nome"] = c.LegalName;
            values["empresa.fantasia"] = c.TradeName;
            values["empresa.documento"] = Document(c.Id);
            values["empresa.endereco"] = Address(c.Street, c.Number, c.Complement, c.District, c.City, c.State);
            values["empresa.telefone"] = Phone(c.Phone);
            values["empresa.email"] = Text(c.Email);
            values["empresa.cidade"] = City(c.City, c.State);
        }
        if (store is not null)
        {
            values["loja.nome"] = await db.Stores.Where(s => s.Id == store).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "";
        }
        var p = partner is null ? null : await db.Partners.AsNoTracking().Where(p => p.Id == partner)
            .Select(p => new
            {
                p.Name, p.Document, p.StateRegistration, p.Email, p.Phone, p.Mobile,
                Address = p.Addresses.OrderByDescending(a => a.IsDefault).ThenByDescending(a => a.Kind == "main").ThenBy(a => a.Id)
                    .Select(a => new { a.Street, a.Number, a.Complement, a.District, a.City, a.State }).FirstOrDefault(),
            }).FirstOrDefaultAsync(ct);
        if (p is not null)
        {
            values["cliente.nome"] = p.Name;
            values["cliente.documento"] = Document(Text(p.Document));
            values["cliente.rg_ie"] = Text(p.StateRegistration);
            values["cliente.email"] = Text(p.Email);
            values["cliente.telefone"] = Phone(Text(p.Mobile).Length > 0 ? p.Mobile : p.Phone);
            if (p.Address is { } a)
            {
                values["cliente.endereco"] = Address(a.Street, a.Number, a.Complement, a.District, a.City, a.State);
            }
        }
        return values;
    }
}

public sealed class ContractTemplateResource : CrudResource<ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>
{
    public override string Route => "/v1/contract-templates";
    public override string Entity => "ContractTemplate";
    public override string Permission => "contract_templates";
    public override IReadOnlyList<string> Search => ["name"];

    protected override IEnumerable<ResourceField<ContractTemplate>> ListFields =>
    [
        ResourceField<ContractTemplate>.Of("kind", e => e.Kind),
        ResourceField<ContractTemplate>.Of("name", e => e.Name),
        ResourceField<ContractTemplate>.Of("body", e => e.Body),
    ];

    public override ContractTemplateResponse ToResponse(ContractTemplate e) => new(e.Id, e.Kind, e.Name, e.Body);

    public override void Apply(ContractTemplateRequest r, ContractTemplate e, CrudContext context)
    {
        e.Kind = r.Kind!;
        e.Name = r.Name!.Trim();
        e.Body = r.Body!.Replace("\r\n", "\n").Trim();
    }

    /// <summary>The kind does not change; the fields of the text are those of the kind</summary>
    public override Task Validate(CrudContext context, ContractTemplate record, ContractTemplate? existing)
    {
        if (existing is not null && existing.Kind != record.Kind)
        {
            throw Problem.Invalid("kind", "O tipo do contrato não muda: exclua este e personalize o outro.").ToException();
        }
        return ContractTemplates.Unknown(record.Kind, record.Body) is { Count: > 0 } unknown
            ? throw Problem.Invalid("body", $"Campo desconhecido no contrato: {string.Join(", ", unknown)}.").ToException()
            : Task.CompletedTask;
    }
}

public sealed record ContractFieldView(string Key, string Label, string Example);

public sealed record ContractTemplateDefault(string Kind, string Name, string Body, IReadOnlyList<ContractFieldView> Fields);

/// <summary>
/// GET /v1/contract-templates/defaults: the text of the platform of each kind, used while the
/// company does not personalize its own, and the fields the text takes, with an example for the preview
/// </summary>
public sealed class ContractTemplateDefaults : EndpointWithoutRequest<List<ContractTemplateDefault>>
{
    public override void Configure()
    {
        Get("/v1/contract-templates/defaults");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("contract_templates.read");
        await Send.OkAsync(ContractDefaults.All.Select(d => new ContractTemplateDefault(d.Kind, d.Name, d.Body,
            ContractTemplates.FieldsOf(d.Kind).Select(f => new ContractFieldView(f.Key, f.Label, f.Example)).ToList())).ToList(), ct);
    }
}

public sealed class ListContractTemplates : ListEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class ExportContractTemplates : ExportEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class CountContractTemplates : CountEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class ContractTemplateTrash : TrashEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class GetContractTemplate : GetEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class CreateContractTemplate : CreateEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class PutContractTemplate : PutEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class DeleteContractTemplate : DeleteEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class ContractTemplateRevisions : RevisionsEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
public sealed class RestoreContractTemplate : RestoreEndpoint<ContractTemplateResource, ContractTemplate, ContractTemplateRequest, ContractTemplateResponse>;
