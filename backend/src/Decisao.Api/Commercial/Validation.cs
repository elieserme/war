using System.Text.RegularExpressions;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Normalizes a required text field and enforces its length bound.</summary>
    private static string Text(string? value, string field = "name", int max = 255) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > max ? throw Invalid(field) : value.Trim();
    /// <summary>Checks decimal precision before storing the supplied number.</summary>
    private static void Number(decimal? value, string field, int scale = 2)
    {
        if (value is decimal n && (n < 0 || n >= 100000000000000m || decimal.Round(n, scale) != n))
            throw Invalid(field);
    }
    /// <summary>Validates a related catalog identifier in the current scope.</summary>
    private async Task Reference<T>(Guid? id, string field) where T : CatalogRow
    {
        if (id.HasValue && !await Rows<T>().AnyAsync(x => x.Id == id, Ct)) throw Invalid(field);
    }
    /// <summary>Keeps the client's UUID v7 or allocates one for a new child row.</summary>
    private static Guid Child(Guid id) => id == Guid.Empty ? Ids.New() : Ids.IsV7(id) ? id : throw Invalid("id");

    /// <summary>Checks the catalog row before the shared write path persists it.</summary>
    private async Task Validate(CatalogRow row, CatalogRow? old)
    {
        switch (row)
        {
            case Unit u:
                u.Code = Text(u.Code, "code", 12).ToUpperInvariant();
                u.Description = Text(u.Description, "description");
                if (u.Decimals is < 0 or > 4) throw Invalid("decimals");
                break;
            case Brand b:
                b.Name = Text(b.Name);
                b.Models = (b.Models ?? []).Select(m => m == null ? throw Invalid("models")
                    : new BrandModel(Child(m.Id), Text(m.Name))).ToArray();
                if (b.Models.DistinctBy(m => m.Id).Count() != b.Models.Length) throw Invalid("models");
                break;
            case Category c:
                c.Name = Text(c.Name);
                c.Slug = Regex.Replace((string.IsNullOrWhiteSpace(c.Slug) ? c.Name : c.Slug).ToLowerInvariant(),
                    @"[^\p{L}0-9]+", "-").Trim('-');
                if (c.Slug.Length == 0) throw Invalid("slug");
                var links = await Rows<Category>().Select(x => new { x.Id, x.ParentId })
                    .ToDictionaryAsync(x => x.Id, x => x.ParentId, Ct);
                links[c.Id] = c.ParentId;
                // Bound both the moved branch and its descendants to the JSON nesting limit.
                foreach (var key in links.Keys)
                {
                    var depth = 0;
                    Guid? cursor = key;
                    while (cursor is Guid node)
                    {
                        if (++depth > 24 || !links.TryGetValue(node, out cursor)) throw Invalid("parentId");
                    }
                }
                break;
            case Color color:
                color.Name = Text(color.Name);
                if (color.Rgb != null && !Regex.IsMatch(color.Rgb, "^#?[0-9a-fA-F]{6}$")) throw Invalid("rgb");
                break;
            case Size size: size.Name = Text(size.Name); break;
            case Product p: await ProductRules(p, old as Product); break;
            case Variant v:
                if (v.IsDefault || old is Variant { IsDefault: true }) throw Invalid("isDefault");
                if (old is Variant prior && prior.ProductId != v.ProductId) throw Invalid("productId");
                var product = await Find<Product>(v.ProductId);
                await VariantRules(v, product);
                if (old == null) BasePackage(v, product.UnitId);
                break;
            case Package p:
                if (p.IsBase || old is Package { IsBase: true }) throw Invalid("isBase");
                if (old is Package previous && (previous.VariantId != p.VariantId || previous.Factor != p.Factor ||
                    previous.UnitId != p.UnitId)) throw Invalid("factor");
                await Reference<Variant>(p.VariantId, "variantId");
                await Reference<Unit>(p.UnitId, "unitId");
                Number(p.Factor, "factor", 4);
                if (p.Factor == 0 || !p.Purchase && !p.Sale) throw Invalid("factor");
                break;
            case Barcode b:
                if (b.Primary || old is Barcode { Primary: true }) throw Invalid("primary");
                await Reference<Package>(b.PackageId, "packageId");
                b.Code = Text(b.Code, "code", 14);
                await CheckCode(b.Code);
                break;
            case PriceList list:
                if (!allStores) throw Problem(403, "forbidden");
                list.Name = Text(list.Name);
                break;
            case Price price: await PriceRules(price, old as Price); break;
            case Partner p:
                PartnerRules(p);
                await Reference<PaymentTerm>(p.DefaultPaymentTermId, "defaultPaymentTermId");
                break;
            case ServiceOrderQuestion question:
                question.Question = Text(question.Question, "question", 500);
                if (question.AnswerType is not ("text" or "yes_no" or "choice")) throw Invalid("answerType");
                question.Options = (question.Options ?? []).Select(o => Text(o, "options")).ToArray();
                if (question.AnswerType == "choice" && (question.Options.Length is < 2 or > 100 ||
                    question.Options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != question.Options.Length))
                    throw Invalid("options");
                break;
            case ContractTemplate template:
                if (template.Kind is not ("service_order" or "sale")) throw Invalid("kind");
                template.Name = Text(template.Name);
                template.Body = Text(template.Body, "body", 32000);
                break;
            case PaymentMethod method:
                method.Name = Text(method.Name);
                if (method.Kind is not ("cash" or "pix" or "debit_card" or "credit_card" or "bank_slip"
                    or "bank_transfer" or "store_credit" or "voucher" or "other")) throw Invalid("kind");
                if (method.FinancialAccountId is Guid bankId)
                {
                    Require("financial_accounts.read");
                    await Bank(bankId);
                }
                Number(method.FeePercent, "feePercent");
                if (method.FeePercent > 100 || method.DaysToSettle is < 0 or > 3650 ||
                    method.MaxInstallments is < 1 or > 120) throw Invalid("paymentMethod");
                break;
            case PaymentTerm term:
                term.Name = Text(term.Name);
                if (term.Installments is not { Length: > 0 and <= 120 } ||
                    term.Installments.Any(i => i == null || i.Days is < 0 or > 36500 || i.Percent is <= 0 or > 100 ||
                        decimal.Round(i.Percent, 4) != i.Percent) ||
                    term.Installments.Sum(i => i.Percent) != 100) throw Invalid("installments");
                term.Installments = term.Installments.OrderBy(i => i.Days).ToArray();
                break;
            default: throw Invalid("request");
        }
    }

    /// <summary>Validates partner identity and contact fields.</summary>
    private static void PartnerRules(Partner p)
    {
        p.Name = Text(p.Name);
        p.Code = string.IsNullOrWhiteSpace(p.Code) ? null : p.Code.Trim().ToUpperInvariant();
        p.Email = p.Email?.Trim().ToLowerInvariant();
        if (p.PersonType is not ("individual" or "company")) throw Invalid("personType");
        if (!p.IsCustomer && !p.IsSupplier) throw Invalid("isCustomer");
        p.Document = string.IsNullOrWhiteSpace(p.Document) ? null : Cnpj.Normalize(p.Document);
        if (p.Document != null && !(p.PersonType == "company" ? Cnpj.IsValid(p.Document) : Cnpj.IsValidCpf(p.Document)))
            throw Invalid("document");
        Number(p.CreditLimit, "creditLimit");
        p.Tags ??= [];
        p.Contacts = (p.Contacts ?? []).Select(c => c == null ? throw Invalid("contacts") :
            c with { Id = Child(c.Id), Name = Text(c.Name), Email = c.Email?.Trim().ToLowerInvariant() }).ToArray();
        p.Addresses = (p.Addresses ?? []).Select(a =>
        {
            if (a == null || !Cnpj.IsValidState(a.State?.ToUpperInvariant() ?? "")) throw Invalid("addresses");
            return a with { Id = Child(a.Id), Street = Text(a.Street), City = Text(a.City), State = a.State!.ToUpperInvariant(),
                Kind = a.Kind ?? "main", Country = a.Country ?? "BR" };
        }).ToArray();
        if (p.Addresses.Count(a => a.IsDefault) > 1 || p.Addresses.DistinctBy(a => a.Id).Count() != p.Addresses.Length)
            throw Invalid("addresses");
        if (p.Contacts.DistinctBy(a => a.Id).Count() != p.Contacts.Length) throw Invalid("contacts");
    }
}
