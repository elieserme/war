using System.Data.Common;
using System.Globalization;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private const int MaxProductIds = 100;

    // Only paged requests prepend a count result to the rows in the same batch.
    private static async Task<long> ReadPageTotalAsync(DbDataReader reader, PageRequest? paging, CancellationToken ct)
    {
        if (!paging.HasValue) return 0;
        await reader.ReadAsync(ct);
        var total = reader.GetInt64(0);
        await reader.NextResultAsync(ct);
        return total;
    }

    private static Guid? ParseOptionalGuid(IQueryCollection q, string name)
    {
        var raw = q[name].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return id;
    }

    private static Guid[] ParseGuidList(IQueryCollection q, string name, int max)
    {
        if (!q.TryGetValue(name, out var values) || values.Count == 0) return [];
        var list = new List<Guid>(values.Count);
        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Guid.TryParse(raw.Trim(), out var id))
                throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
            list.Add(id);
            if (list.Count > max)
                throw ProblemException.BadRequest($"Máximo de {max} valores em '{name}'.");
        }
        return [.. list];
    }

    private static DateOnly? ParseOptionalDate(IQueryCollection q, string name)
    {
        var raw = q[name].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return d;
    }

    private static bool IsFlagTrue(IQueryCollection q, string name) =>
        string.Equals(q[name].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

    private static string FormatScale(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero).ToString("F" + places, CultureInfo.InvariantCulture);
}
