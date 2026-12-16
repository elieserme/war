using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Sales;

/// <summary>A party of a printed document</summary>
public sealed record Party(string Name, string? Document, string? Email, string? Phone, string? Address);

/// <summary>The store of a printed document: openingHours is its opening hours, as typed</summary>
public sealed record StoreParty(string Name, string? Document, string? Email, string? Phone, string? Address, string? OpeningHours);

/// <summary>The data of a printed document (04 §8): company, store, customer, ready for the layout</summary>
public static class Printing
{
    public static async Task<Party?> Company(AppDbContext db, string company)
    {
        var c = await db.Sql.FirstAll<Domain.Entities.Company>($"t.id = {company}");
        return c is null ? null : new Party(c.LegalName, c.Id, c.Email, c.Phone, Address(c.Street, c.Number, c.District, c.City, c.State));
    }

    /// <summary>The store with its own contact and address, when it has them (its documents print them)</summary>
    public static async Task<StoreParty?> Store(AppDbContext db, Guid? store)
    {
        var s = store is null ? null : await db.Sql.Find<Domain.Entities.Store>(store.Value);
        return s is null ? null : new StoreParty(s.Name, s.Cnpj, s.Email, s.Phone,
            s.Street is not null || s.City is not null ? Address(s.Street, s.Number, s.District, s.City, s.State) : null, s.OpeningHours);
    }

    /// <summary>A partner with its address: the default one, else the main one, else the oldest</summary>
    public static async Task<Party?> Partner(AppDbContext db, Guid? partner)
    {
        var p = partner is null ? null : await db.Sql.Find<Domain.Entities.Partner>(partner.Value);
        if (p is null)
        {
            return null;
        }
        var a = await db.Sql.First<Domain.Entities.PartnerAddress>($"t.partner_id = {p.Id}",
            "t.is_default desc, (t.kind = 'main') desc, t.created_at");
        return new Party(p.Name, p.Document, p.Email, p.Phone, a is null ? null : Address(a.Street, a.Number, a.District, a.City, a.State));
    }

    /// <summary>The customer of the document, with the partner's e-mail and phone</summary>
    public static async Task<Party> Customer(AppDbContext db, Guid? partner, string? name, string? document)
    {
        var contact = partner is null ? null : await db.Sql.Find<Domain.Entities.Partner>(partner.Value);
        return new Party(string.IsNullOrEmpty(name) ? "Consumidor final" : name, string.IsNullOrEmpty(document) ? null : document,
            contact?.Email, contact?.Phone, null);
    }

    private static string? Address(string? street, string? number, string? district, string? city, string? state)
    {
        var parts = new List<string>();
        if (street is not null)
        {
            parts.Add(number is not null ? street + ", " + number : street);
        }
        if (district is not null)
        {
            parts.Add(district);
        }
        if (city is not null)
        {
            parts.Add(state is not null ? city + "/" + state : city);
        }
        return parts.Count == 0 ? null : string.Join(" — ", parts);
    }
}
