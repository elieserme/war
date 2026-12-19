using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Api.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record TaxReference(string Ncm, string? Cest, string Description, string Source,
    DateOnly From, DateOnly? Until);

internal sealed record ReferenceCatalog([property: JsonRequired] int Revision,
    [property: JsonRequired] bool Enforce, TaxReference[] Entries)
{
    internal bool Valid()
    {
        if (Entries is not { Length: <= 20000 }) return false;
        static bool Numeric(string? code, int size) => code?.Length == size && code.All(char.IsAsciiDigit);
        foreach (var row in Entries)
        {
            if (row == null || row.From == default || row.Until < row.From ||
                string.IsNullOrWhiteSpace(row.Description) || row.Description.Length > 4096 ||
                string.IsNullOrWhiteSpace(row.Source) || row.Source.Length > 250) return false;
            if (row.Cest == null)
            {
                if (!Numeric(row.Ncm,8)) return false;
            }
            else if (!Numeric(row.Cest,7) || row.Ncm is not { Length: 2 or >= 4 and <= 8 } ||
                !row.Ncm.All(char.IsAsciiDigit)) return false;
        }
        foreach (var group in Entries.GroupBy(x => (x.Ncm,x.Cest)))
        {
            DateOnly? end = null;
            foreach (var row in group.OrderBy(x => x.From))
            {
                if (row.From <= end) return false;
                end = row.Until ?? DateOnly.MaxValue;
            }
        }
        return !Enforce || Entries.Any(x => x.Cest == null);
    }

    internal string? Problem(ClassificationFix value, DateOnly day)
    {
        if (!Enforce) return null;
        bool Active(TaxReference row) => row.From <= day && (row.Until == null || day <= row.Until);
        var codes = Entries.Where(x => x.Cest == null && x.Ncm == value.Ncm);
        if (!codes.Any(Active)) return codes.Any() ? "ncm_inactive" : "ncm_unknown";
        if (value.Cest == null) return null;
        var links = Entries.Where(x => x.Cest == value.Cest);
        if (!links.Any(Active)) return links.Any() ? "cest_inactive" : "cest_unknown";
        return links.Any(x => Active(x) && value.Ncm.StartsWith(x.Ncm,StringComparison.Ordinal))
            ? null : "cest_mismatch";
    }
}

internal sealed partial class FiscalService
{
    private const string ReferenceColumn = "ClassificationReferences";
    private static DateOnly ReferenceDay() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"America/Sao_Paulo"));
    private static ReferenceCatalog DecodeReferences(string? json) =>
        json == null ? new(0,false,[]) : JsonSerializer.Deserialize<ReferenceCatalog>(json)!;

    private async Task<ReferenceCatalog> References(Guid store) =>
        DecodeReferences(await Rows<Issuer>(store).Select(x => EF.Property<string?>(x,ReferenceColumn)).SingleOrDefaultAsync(Ct));

    internal async Task<IResult> GetReferences(Guid store)
    {
        if (await Check(store,"read") is { } denied) return denied;
        return Results.Ok(await References(store));
    }

    internal async Task<IResult> SaveReferences(Guid store, ReferenceCatalog input)
    {
        if (await Check(store,"manage") is { } denied) return denied;
        if (!input.Valid()) return Error(422,"invalid_references");
        await CatalogService.LockCompany(db,CompanyId,Ct);
        var issuer = await Rows<Issuer>(store).AsTracking().SingleOrDefaultAsync(Ct);
        if (issuer == null) return Missing();
        var column = db.Entry(issuer).Property<string?>(ReferenceColumn);
        if (DecodeReferences(column.CurrentValue).Revision != input.Revision) return Error(409,"stale_references");
        var next = input with { Revision = input.Revision + 1 };
        column.CurrentValue = JsonSerializer.Serialize(next);
        return Results.Ok(next);
    }
}
