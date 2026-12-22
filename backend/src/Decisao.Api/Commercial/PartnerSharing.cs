using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    // Serialize enrollment with partner writes before resolving membership.
    /// <summary>Serializes membership checks for cross-company partner changes.</summary>
    private Task LockMembership() => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({Tenant.ToString()}, 74))", Ct);

    /// <summary>Protects the partner catalog while its sharing policy changes.</summary>
    private async Task<Guid[]> LockPartnerCatalog()
    {
        await LockMembership();
        var links = db.Set<PartnerCatalog>();
        var members = await links.Where(x => links.Any(y => y.CompanyId == Company && y.CatalogId == x.CatalogId))
            .Select(x => x.CompanyId).ToArrayAsync(Ct);
        foreach (var id in members.Append(Company).Distinct().Order()) await LockCompany(db, id, Ct);
        return members.Where(id => id != Company).ToArray();
    }

    /// <summary>Checks the active partner sharing policy for this company.</summary>
    internal async Task<IResult> SharePartners(Guid peer)
    {
        await LockMembership();
        foreach (var id in new[] { Company, peer }.Order()) await LockCompany(db, id, Ct);
        var links = await db.Set<PartnerCatalog>().Where(x => x.CompanyId == Company || x.CompanyId == peer)
            .ToArrayAsync(Ct);
        if (links.Length == 2 && links[0].CatalogId == links[1].CatalogId) return Results.NoContent();
        if (links.Length != 0 || await db.Set<Partner>().AnyAsync(Ct)) throw Problem(409, "in_use");

        var catalog = Ids.New();
        await InPartnerCompany(peer, async target =>
        {
            if (await target.Set<Partner>().AnyAsync(Ct)) throw Problem(409, "in_use");
            target.Add(new PartnerCatalog(Tenant, peer, catalog));
        });
        db.Add(new PartnerCatalog(Tenant, Company, catalog));
        return Results.NoContent();
    }

    // A separate tracker keeps each revision and sync cursor in its own company.
    // Only server-resolved members may enter this scope. Failures roll back the outer transaction.
    /// <summary>Runs partner work in the target company's database scope.</summary>
    private async Task InPartnerCompany(Guid peer, Func<AppDbContext, Task> write)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
        await using var target = new AppDbContext(options, db.Scope with { CompanyId = peer });
        await target.Database.UseTransactionAsync(db.Database.CurrentTransaction!.GetDbTransaction(), Ct);
        await target.Database.ExecuteSqlAsync($"SELECT set_config('app.company_id', {peer.ToString()}, true)", Ct);
        await write(target);
        await target.SaveChangesAsync(Ct);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.company_id', {Company.ToString()}, true)", Ct);
    }

    /// <summary>Propagates a partner change to participating companies.</summary>
    private async Task PublishPartner(AppDbContext target, Partner source, bool create)
    {
        var row = await target.Set<Partner>().SingleOrDefaultAsync(x => x.Id == source.Id, Ct);
        if (create)
        {
            if (row != null) throw Problem(409, "operation_conflict");
            row = new Partner { Id = source.Id, TenantId = Tenant, CompanyId = target.Scope.CompanyId,
                IsCustomer = source.IsCustomer, IsSupplier = source.IsSupplier };
            target.Add(row);
        }
        if (row == null || row.Deleted) throw Problem(409, "operation_conflict");
        row.PersonType = source.PersonType;
        row.Document = source.Document;
        row.Name = source.Name;
        row.TradeName = source.TradeName;
        row.StateRegistration = source.StateRegistration;
        row.IeIndicator = source.IeIndicator;
        row.MunicipalRegistration = source.MunicipalRegistration;
        row.BirthDate = source.BirthDate;
        row.Email = source.Email;
        row.Phone = source.Phone;
        row.Mobile = source.Mobile;
        row.Whatsapp = source.Whatsapp;
        row.Addresses = source.Addresses;
        row.Contacts = source.Contacts;
    }
}
