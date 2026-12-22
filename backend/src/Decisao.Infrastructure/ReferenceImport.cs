using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Decisao.Infrastructure.References;

public sealed record TaxReference(string Ncm, string? Cest, string Description, string Source,
    DateOnly From, DateOnly? Until);

public sealed record ReferenceCatalog([property: JsonRequired] int Revision,
    [property: JsonRequired] bool Enforce, TaxReference[] Entries)
{
    /// <summary>Checks reference entries and their effective date constraints.</summary>
    public bool Valid()
    {
        if (Entries is not { Length: <= 20000 }) return false;
        // Checks the digit count of a reference identifier.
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

    /// <summary>Explains an NCM or CEST inconsistency in the reference catalog.</summary>
    public string? Problem(string ncm, string? cest, DateOnly day)
    {
        if (!Enforce) return null;
        // Checks whether a reference applies on the requested date.
        bool Active(TaxReference row) => row.From <= day && (row.Until == null || day <= row.Until);
        var codes = Entries.Where(x => x.Cest == null && x.Ncm == ncm);
        if (!codes.Any(Active)) return codes.Any() ? "ncm_inactive" : "ncm_unknown";
        if (cest == null) return null;
        var links = Entries.Where(x => x.Cest == cest);
        if (!links.Any(Active)) return links.Any() ? "cest_inactive" : "cest_unknown";
        return links.Any(x => Active(x) && ncm.StartsWith(x.Ncm,StringComparison.Ordinal))
            ? null : "cest_mismatch";
    }
}

public static class ReferenceImport
{
    public const int Limit = 12 * 1024 * 1024;
    private static readonly HttpClient Client = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = Limit };

    /// <summary>Obtains the reference source for a preview.</summary>
    public static Task<byte[]> Download(CancellationToken ct) => Client.GetByteArrayAsync(
        "https://portalunico.siscomex.gov.br/classif/api/publico/nomenclatura/download/json?perfil=PUBLICO",ct);

    /// <summary>Converts a source date to the catalog's calendar representation.</summary>
    private static DateOnly Date(string value) =>
        DateOnly.ParseExact(value,["dd/MM/yyyy","yyyy-MM-dd"],CultureInfo.InvariantCulture,DateTimeStyles.None);

    /// <summary>Normalizes a classification identifier from the source.</summary>
    private static string Code(string value)
    {
        var digits = value.Trim().Replace(".","");
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) throw new FormatException();
        return digits;
    }

    /// <summary>Reads an individual field from a source record.</summary>
    private static string Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key,out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : throw new FormatException();

    /// <summary>Parses NCM entries into reference records.</summary>
    public static IEnumerable<TaxReference> Ncm(string text)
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

    /// <summary>Parses CEST entries and their associated classifications.</summary>
    public static IEnumerable<TaxReference> Cest(string text)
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

    /// <summary>Compares imported references with the existing catalog before publication.</summary>
    public static (ReferenceCatalog Catalog, TaxReference[] Added, TaxReference[] Changed, TaxReference[] Missing)
        Compare(ReferenceCatalog current, IEnumerable<TaxReference> input, bool cest, DateOnly day)
    {
        // Identifies corresponding reference entries across versions.
        static (string,string?) Key(TaxReference entry) => (entry.Ncm,entry.Cest);
        // Filters references by their validity interval.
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
