using System.Text.RegularExpressions;

namespace Decisao.Core.Api.Features.Sync;

/// <summary>Maps synced PostgreSQL tables to sync entity names and scans write SQL.</summary>
public static partial class SyncedTables
{
    public const string Channel = "decisao_sync";
    public const string All = "*";

    public static readonly IReadOnlyDictionary<string, string> Entities = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["store"] = "store",
        ["warehouse"] = "warehouse",
        ["product_category"] = "category",
        ["unit"] = "unit",
        ["brand"] = "brand",
        ["payment_method"] = "payment_method",
        ["payment_term"] = "payment_term",
        ["product"] = "product",
        ["service_order_question"] = "service_order_question",
        ["stock_balance"] = "stock_balance",
        ["partner"] = "partner",
        ["cash_session"] = "cash_session",
        ["sales_order"] = "sales_order",
        ["service_order"] = "service_order",
    };

    [GeneratedRegex("""\b(?:update|insert\s+into|delete\s+from)\s+(?:only\s+)?(?:"?public"?\.)?"?(?:active_)?([a-z_0-9]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex WrittenRegex();

    public static void Note(string sql, HashSet<string> touched)
    {
        foreach (Match m in WrittenRegex().Matches(sql))
        {
            if (Entities.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var entity))
                touched.Add(entity);
        }
    }
}
