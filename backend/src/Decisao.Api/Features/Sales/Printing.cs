using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Sales;

/// <summary>A party of a printed document</summary>
public sealed record Party(string Name, string? Document, string? Email, string? Phone, string? Address);

/// <summary>The data of a printed document (04 §8): company, store, customer, ready for the layout</summary>
public static class Printing
{
    public static async Task<Party?> Company(AppDbContext db, string company)
    {
        var c = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == company);
        return c is null ? null : new Party(c.LegalName, c.Id, c.Email, c.Phone, Address(c.Street, c.Number, c.District, c.City, c.State));
    }

    public static async Task<Party?> Store(AppDbContext db, Guid? store)
    {
        var s = store is null ? null : await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == store);
        return s is null ? null : new Party(s.Name, s.Cnpj, null, null, null);
    }

    /// <summary>The customer of the document, with the partner's e-mail and phone</summary>
    public static async Task<Party> Customer(AppDbContext db, Guid? partner, string? name, string? document)
    {
        var contact = partner is null ? null
            : await db.Partners.Where(p => p.Id == partner).Select(p => new { p.Email, p.Phone }).FirstOrDefaultAsync();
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
