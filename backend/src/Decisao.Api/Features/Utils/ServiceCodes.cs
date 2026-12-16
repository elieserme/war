using System.Text;
using System.Text.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using FastEndpoints;

namespace Decisao.Api.Features.Utils;

/// <summary>A code of the national list, with its description and the one of its item</summary>
public sealed record ServiceCode(string Code, string Description, string Item);

/// <summary>
/// The national service list of the NFS-e (docs/11 §11.2): the códigos de tributação nacional of
/// 6 digits (item, subitem and desdobro), from the list of the portal of the NFS-e
/// </summary>
public static class ServiceCodes
{
    private static readonly List<(ServiceCode Code, string Folded)> All = Load();
    private static readonly Dictionary<string, ServiceCode> ByCode = All.ToDictionary(c => c.Code.Code, c => c.Code);

    private static List<(ServiceCode, string)> Load()
    {
        using var stream = typeof(ServiceCodes).Assembly.GetManifestResourceStream("Decisao.Api.Features.Utils.servicecodes.json")
            ?? throw new InvalidOperationException("servicecodes.json is not embedded");
        var list = Common.Json.JsonConventions.Deserialize<List<ServiceCode>>(stream,
            Common.Json.JsonConventions.Defaults(new JsonSerializerOptions(JsonSerializerDefaults.Web))) ?? [];
        return list.Select(c => (c, Fold(c.Description + " " + c.Item))).ToList();
    }

    /// <summary>A text in lower case and without the accents of Portuguese</summary>
    public static string Fold(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (var r in text.ToLowerInvariant())
        {
            b.Append(r switch
            {
                'á' or 'à' or 'â' or 'ã' or 'ä' => 'a',
                'é' or 'è' or 'ê' or 'ë' => 'e',
                'í' or 'ì' or 'î' or 'ï' => 'i',
                'ó' or 'ò' or 'ô' or 'õ' or 'ö' => 'o',
                'ú' or 'ù' or 'û' or 'ü' => 'u',
                'ç' => 'c',
                'ñ' => 'n',
                _ => r,
            });
        }
        return b.ToString();
    }

    /// <summary>The digits of a code as typed ("01.05.01" → "010501")</summary>
    public static string Normalize(string text) => new(text.Where(r => r is >= '0' and <= '9').ToArray());

    /// <summary>The code of the list, typed with or without the dots</summary>
    public static ServiceCode? Find(string text) => ByCode.GetValueOrDefault(Normalize(text));

    /// <summary>
    /// Up to limit codes starting with the digits of q (with or without dots), or whose
    /// description has every word of q; without q, the first ones
    /// </summary>
    public static List<ServiceCode> Search(string q, int limit)
    {
        q = q.Trim();
        var digits = Normalize(q);
        var byCode = digits.Length > 0 && q.Trim("0123456789. -".ToCharArray()).Length == 0;
        var words = Fold(q).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = new List<ServiceCode>();
        foreach (var (code, folded) in All)
        {
            if (byCode ? code.Code.StartsWith(digits, StringComparison.Ordinal) : words.All(w => folded.Contains(w, StringComparison.Ordinal)))
            {
                found.Add(code);
                if (found.Count == limit)
                {
                    break;
                }
            }
        }
        return found;
    }
}

/// <summary>GET /v1/utils/service-codes?q=, for any signed-in user</summary>
public sealed class SearchServiceCodes : EndpointWithoutRequest<List<ServiceCode>>
{
    public override void Configure()
    {
        Get("/v1/utils/service-codes");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        await Send.OkAsync(ServiceCodes.Search(Query<string>("q", isRequired: false) ?? "", 20), ct);
    }
}

/// <summary>GET /v1/utils/service-codes/{code}, typed with or without the dots</summary>
public sealed class GetServiceCode : EndpointWithoutRequest<ServiceCode>
{
    public override void Configure()
    {
        Get("/v1/utils/service-codes/{code}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        await Send.OkAsync(ServiceCodes.Find(Route<string>("code") ?? "") ?? throw Problem.NotFound().ToException(), ct);
    }
}
