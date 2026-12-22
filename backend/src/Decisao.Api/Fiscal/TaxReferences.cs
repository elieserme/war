using Decisao.Infrastructure.References;
using System.Text.Json;
using Decisao.Api.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalReferencesService(FiscalContext context, FiscalTaxService taxes) : FiscalService(context)
{
    private const string ReferenceColumn = "ClassificationReferences";
    /// <summary>Resolves the effective date of the reference data query.</summary>
    private static DateOnly ReferenceDay() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"America/Sao_Paulo"));
    /// <summary>Reconstructs catalog data from its persisted representation.</summary>
    private static ReferenceCatalog DecodeReferences(string? json) =>
        json == null ? new(0,false,[]) : JsonSerializer.Deserialize<ReferenceCatalog>(json)!;

    /// <summary>Loads the establishment's fiscal reference catalog.</summary>
    private async Task<ReferenceCatalog> References(Guid store) =>
        DecodeReferences(await Rows<Issuer>(store).Select(x => EF.Property<string?>(x,ReferenceColumn)).SingleOrDefaultAsync(Ct));

    /// <summary>Records a reference catalog change for traceability.</summary>
    internal async Task<IResult> ReferenceLog(Guid store)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read")) return Error(403,"forbidden");
        var json = await Rows<Issuer>(store).Select(x => EF.Property<string?>(x,ReferenceHistory.Column)).SingleOrDefaultAsync(Ct);
        return Results.Ok(ReferenceHistory.Read(json));
    }

    /// <summary>Returns the current fiscal reference data for review.</summary>
    internal async Task<IResult> GetReferences(Guid store)
    {
        if (await Check(store,"read") is { } denied) return denied;
        return Results.Ok(await References(store));
    }

    /// <summary>Validates and records a new reference catalog revision.</summary>
    internal async Task<IResult> SaveReferences(Guid store, ReferenceCatalog input)
    {
        if (await Check(store,"manage") is { } denied) return denied;
        if (!input.Valid()) return Error(422,"invalid_references");
        await CommercialService.LockCompany(db,CompanyId,Ct);
        var issuer = await Rows<Issuer>(store).AsTracking().SingleOrDefaultAsync(Ct);
        if (issuer == null) return Missing();
        var column = db.Entry(issuer).Property<string?>(ReferenceColumn);
        if (DecodeReferences(column.CurrentValue).Revision != input.Revision) return Error(409,"stale_references");
        var next = input with { Revision = input.Revision + 1 };
        column.CurrentValue = JsonSerializer.Serialize(next);
        ReferenceHistory.Append(db,issuer,ReferenceEvent.Saved(DateTimeOffset.UtcNow,next));
        return Results.Ok(next);
    }
}
