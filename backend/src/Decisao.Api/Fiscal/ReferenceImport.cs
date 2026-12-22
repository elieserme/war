using Decisao.Infrastructure.References;
using System.Text;
using System.Text.Json;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalReferencesService
{
    /// <summary>Shows reference data changes before publication.</summary>
    internal async Task<IResult> PreviewReferences(Guid store, string kind)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("fiscal.manage") || !can("products.read")) return Error(403,"forbidden");
        if (!await Rows<Issuer>(store).AnyAsync(Ct)) return Missing();
        if (kind is not ("siscomex" or "ncm" or "cest")) return Error(422,"invalid_reference_file");
        try
        {
            byte[] bytes;
            if (kind == "siscomex") bytes = await ReferenceImport.Download(Ct);
            else
            {
                if (http.Request.ContentLength is not (> 0 and <= ReferenceImport.Limit)) return Error(422,"invalid_reference_file");
                bytes = new byte[(int)http.Request.ContentLength.Value];
                await http.Request.Body.ReadExactlyAsync(bytes,Ct);
            }
            var text = new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
            var cest = kind == "cest";
            var (catalog,added,changed,missing) = ReferenceImport.Compare(await References(store),
                cest ? ReferenceImport.Cest(text) : ReferenceImport.Ncm(text),cest,ReferenceDay());
            var affected = added.Concat(changed).Concat(missing).ToArray();
            var codes = affected.Select(x => x.Cest ?? x.Ncm).Distinct().ToArray();
            var products = await EditableProducts().AsNoTracking()
                .Where(x => cest ? x.Cest != null && codes.Contains(x.Cest) : x.Ncm != null && codes.Contains(x.Ncm))
                .OrderBy(x => x.Sku).Select(x => new { x.Sku,x.Name,x.Ncm,x.Cest }).ToListAsync(Ct);
            var links = affected.ToLookup(x => x.Cest);
            var matches = products.Where(p => !cest || links[p.Cest].Any(x =>
                p.Ncm?.StartsWith(x.Ncm,StringComparison.Ordinal) == true)).ToArray();
            return Results.Ok(new { catalog,added,changed,missing,productCount = matches.Length,products = matches.Take(100) });
        }
        catch (Exception e) when (e is FormatException or JsonException or DecoderFallbackException)
        {
            return Error(422,"invalid_reference_file");
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !Ct.IsCancellationRequested))
        {
            return Error(502,"siscomex_unavailable");
        }
    }
}
