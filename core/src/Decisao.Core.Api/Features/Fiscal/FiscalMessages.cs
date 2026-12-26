using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static JsonArray NormalizeMessages(string json)
    {
        var result = new JsonArray();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            if (JsonNode.Parse(json) is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    if (node is not JsonObject o) continue;
                    var code = GetString(o, "code") ?? string.Empty;
                    var description = GetString(o, "description") ?? GetString(o, "message") ?? string.Empty;
                    var correction = BlankToNull(GetString(o, "correction"));
                    result.Add((JsonNode)new JsonObject
                    {
                        ["code"] = code,
                        ["description"] = description,
                        ["correction"] = correction
                    });
                }
            }
        }
        catch
        {
            // Ignore malformed JSON messages
        }
        return result;
    }

    private static JsonArray MakeMessagesArray(params (string Code, string Description, string? Correction)[] items)
    {
        var arr = new JsonArray();
        foreach (var (code, desc, corr) in items)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["code"] = code,
                ["description"] = desc,
                ["correction"] = string.IsNullOrEmpty(corr) ? null : corr
            });
        }
        return arr;
    }
}
