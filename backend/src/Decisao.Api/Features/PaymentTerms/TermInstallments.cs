using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.PaymentTerms;

/// <summary>An installment of a term as numbers; null for what is missing or of another type</summary>
public sealed record TermInstallment(long? Days, decimal? Percent)
{
    public static List<TermInstallment> Of(JsonArray? list) =>
        (list ?? []).Select(item => item as JsonObject).Select(o => new TermInstallment(ReadDays(o?["days"]), ReadPercent(o?["percent"]))).ToList();

    private static long? ReadDays(JsonNode? node) => node?.GetValueKind() switch
    {
        JsonValueKind.Number when long.TryParse(node.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => n,
        JsonValueKind.String when long.TryParse(((string)node!).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s) => s,
        _ => null,
    };

    private static decimal? ReadPercent(JsonNode? node) => node?.GetValueKind() switch
    {
        JsonValueKind.Number => JsonConventions.ParseDecimal(node.ToJsonString()),
        JsonValueKind.String => JsonConventions.ParseDecimal((string)node!),
        _ => null,
    };
}
