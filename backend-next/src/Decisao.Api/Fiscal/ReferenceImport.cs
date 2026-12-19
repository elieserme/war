using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal static class ReferenceImport
{
    internal const int Limit = 12 * 1024 * 1024;
    private static readonly HttpClient Client = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = Limit };

    internal static Task<byte[]> Download(CancellationToken ct) => Client.GetByteArrayAsync(
        "https://portalunico.siscomex.gov.br/classif/api/publico/nomenclatura/download/json?perfil=PUBLICO",ct);

    private static DateOnly Date(string value) =>
        DateOnly.ParseExact(value,["dd/MM/yyyy","yyyy-MM-dd"],CultureInfo.InvariantCulture,DateTimeStyles.None);

    private static string Code(string value)
    {
        var digits = value.Trim().Replace(".","");
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) throw new FormatException();
        return digits;
    }

    private static string Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key,out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : throw new FormatException();

    internal static IEnumerable<TaxReference> Ncm(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        var act = Field(root,"Ato");
        if (act.Length == 0 || !root.TryGetProperty("Nomenclaturas",out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new FormatException();
        foreach (var row in rows.EnumerateArray())
        {
            var code = Code(Field(row,"Codigo"));
            if (code.Length is 2 or >= 4 and < 8) continue;
            if (code.Length != 8) throw new FormatException();
            var end = Date(Field(row,"Data_Fim"));
            yield return new(code,null,Field(row,"Descricao"),"Siscomex · " + act,
                Date(Field(row,"Data_Inicio")),end == DateOnly.MaxValue ? null : end);
        }
    }

    internal static IEnumerable<TaxReference> Cest(string text)
    {
        using var reader = new StringReader(text);
        if (reader.ReadLine() != "NCM\tCEST\tDescricao\tAto\tInicio\tFim") throw new FormatException();
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.Split('\t',StringSplitOptions.TrimEntries);
            if (cells.Length != 6 || cells[3].Length == 0) throw new FormatException();
            yield return new(Code(cells[0]),Code(cells[1]),cells[2],cells[3],Date(cells[4]),
                cells[5].Length == 0 ? null : Date(cells[5]));
        }
    }

    internal static (ReferenceCatalog Catalog, TaxReference[] Added, TaxReference[] Changed, TaxReference[] Missing)
        Compare(ReferenceCatalog current, IEnumerable<TaxReference> input, bool cest, DateOnly day)
    {
        static (string,string?) Key(TaxReference entry) => (entry.Ncm,entry.Cest);
        bool Active(TaxReference entry) => entry.From <= day && (entry.Until == null || entry.Until >= day);
        var active = current.Entries.Where(x => (x.Cest != null) == cest && Active(x)).ToDictionary(Key);
        var seen = new HashSet<(string,string?)>();
        var entries = current.Entries.ToList();
        var added = new List<TaxReference>();
        var changed = new List<TaxReference>();
        var replaced = new HashSet<TaxReference>();
        foreach (var row in input)
        {
            if (!Active(row) || !seen.Add(Key(row)) || seen.Count > 20000) throw new FormatException();
            if (!active.TryGetValue(Key(row),out var old)) added.Add(row);
            else
            {
                if (old == row) continue;
                if (row.From < old.From) throw new FormatException();
                replaced.Add(old);
                if (row.From > old.From) entries.Add(old with { Until = row.From.AddDays(-1) });
                changed.Add(row);
            }
            entries.Add(row);
        }
        if (seen.Count == 0) throw new FormatException();
        entries.RemoveAll(replaced.Contains);
        var catalog = current with { Entries = entries.ToArray() };
        if (!catalog.Valid()) throw new FormatException();
        return (catalog,added.ToArray(),changed.ToArray(),active.Values.Where(x => !seen.Contains(Key(x))).ToArray());
    }
}

internal sealed partial class FiscalService
{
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
