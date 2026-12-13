using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.Sales;

/// <summary>
/// The settings of the company that the counter follows (GET /v1/companies/current/settings, docs/02 §11,
/// docs/12 §3.1): the discount a seller gives without approval, whether the stock may go negative and
/// whether a cash payment needs an open cash session. The sync reads them after each pull and keeps them
/// in the meta table of the company's database, so they hold offline; before the first read, the
/// defaults of the API. The API still decides when the sale arrives.
/// </summary>
public sealed record CompanySettings(long MaxDiscountWithoutApproval, bool AllowNegativeStock, bool RequireCashSession)
{
    public const string MetaKey = "company_settings";

    /// <summary>The defaults of the API: 10%, no negative stock, the cash session required.</summary>
    public static readonly CompanySettings Default = new(1000, false, true);

    /// <summary>The settings of an answer of the API; a key missing keeps its default.</summary>
    public static CompanySettings Of(JsonNode? node)
    {
        if (node is not JsonObject)
            return Default;
        var percent = node.Str("maxDiscountPercentWithoutApproval");
        return new CompanySettings(
            percent.Length > 0 && TryParsePercent(percent, out var limit) && limit >= 0 ? limit : Default.MaxDiscountWithoutApproval,
            node.Bool("allowNegativeStock", Default.AllowNegativeStock),
            node.Bool("requireCashSession", Default.RequireCashSession));
    }

    /// <summary>The settings kept here (the defaults before the first sync).</summary>
    public static CompanySettings Load(LocalDb db)
    {
        var text = db.GetMeta(MetaKey);
        if (text.Length == 0)
            return Default;
        try
        {
            return Of(JsonNode.Parse(text));
        }
        catch (System.Text.Json.JsonException)
        {
            return Default;
        }
    }

    public static void Save(LocalDb db, JsonNode answer) => db.SetMeta(MetaKey, answer.ToJsonString());

    /// <summary>Reads the settings of the API and keeps them; a refusal of the API (an old server, a 403)
    /// keeps what was kept. No network throws NetworkException, as the pull.</summary>
    public static async Task<CompanySettings> RefreshAsync(LocalDb db, ApiClient api, CancellationToken ct = default)
    {
        try
        {
            if (await api.GetAsync("/companies/current/settings", ct).ConfigureAwait(false) is JsonObject answer)
            {
                Save(db, answer);
                return Of(answer);
            }
        }
        catch (ApiException e) when (e.Status != 401)
        {
        }
        return Load(db);
    }
}
