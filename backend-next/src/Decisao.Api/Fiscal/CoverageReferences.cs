using Decisao.Infrastructure.References;

namespace Decisao.Api.Fiscal;

// One index for the full catalog. A CEST may match more than one NCM prefix.
internal sealed class CoverageReferences
{
    private readonly bool enabled;
    private readonly HashSet<(string Ncm,string? Cest)> active = [];
    private readonly HashSet<(string Ncm,string? Cest)> expired = [];

    internal CoverageReferences(ReferenceCatalog catalog,DateOnly day)
    {
        enabled = catalog.Enforce;
        if (!enabled) return;
        foreach (var row in catalog.Entries)
        {
            if (row.From > day) continue;
            var target = row.Until < day ? expired : active;
            target.Add((row.Ncm,row.Cest));
        }
    }

    internal string? Check(string? ncm,string? cest)
    {
        if (!enabled || ncm is not { Length: 8 } || !ncm.All(char.IsAsciiDigit)) return null;
        bool Matches(HashSet<(string Ncm,string? Cest)> index)
        {
            if (cest == null) return false;
            for (int length=8;length>=2;length--)
                if (index.Contains((ncm[..length],cest))) return true;
            return false;
        }
        var validNcm = active.Contains((ncm,null));
        if (!validNcm && expired.Contains((ncm,null))) return "ncm_expired";
        if (cest != null && !Matches(active))
            return Matches(expired) ? "cest_expired" : "cest_unmatched";
        return validNcm ? null : "ncm_unmatched";
    }
}
