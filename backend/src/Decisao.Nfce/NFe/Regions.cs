using Decisao.Domain.Fiscal;
using System.Xml.Linq;

namespace Decisao.Nfce;

internal static class Regions
{
    /// <summary>Resolves the numeric jurisdiction code for a state.</summary>
    public static string Code(string state) => NfeJurisdiction.Find(state)?.Code ?? throw new Unsupported("state");

    /// <summary>Checks that the municipality belongs to the specified state.</summary>
    public static bool Matches(string state,string? municipality) => municipality is { Length: 7 }
        && municipality.All(char.IsAsciiDigit) && municipality.StartsWith(Code(state),StringComparison.Ordinal);

    /// <summary>Resolves local fiscal time from the issuer's state and municipality.</summary>
    public static TimeZoneInfo Zone(string state,string municipality)
    {
        var zone = state switch
        {
            "AC" => "Rio_Branco",
            "AM" when municipality is "1300201" or "1300607" or "1300706" or "1301407" or "1301506"
                or "1301654" or "1301803" or "1301951" or "1302306" or "1302405" or "1303502"
                or "1303908" or "1304062" => "Eirunepe",
            "AM" => "Manaus", "RO" => "Porto_Velho", "RR" => "Boa_Vista",
            "MT" => "Cuiaba", "MS" => "Campo_Grande", "PE" when municipality == "2605459" => "Noronha",
            "PA" or "AP" => "Belem", "TO" => "Araguaina", "BA" => "Bahia",
            "MA" or "PI" or "CE" or "RN" or "PB" => "Fortaleza",
            "PE" => "Recife", "SE" or "AL" => "Maceio", _ => "Sao_Paulo"
        };
        return TimeZoneInfo.FindSystemTimeZoneById("America/"+zone);
    }

    /// <summary>Chooses the jurisdiction's homologation URLs.</summary>
    public static (string Qr,string Lookup) Homologation(string state)
    {
        // Preserve the original SP endpoint for previously stored test requests.
        if (state == "SP") return ("https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode",
            "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta");
        var source = typeof(Unimake.Business.DFe.Xml.NFe.NFe).Assembly;
        using var resource = source.GetManifestResourceStream($"Unimake.Business.DFe.Servicos.Config.NFCe.{state}.xml")
            ?? throw new Unsupported("portal");
        var config = XDocument.Load(resource);
        // Reads the selected regional value.
        string Value(string name) => config.Descendants(name).SingleOrDefault()?.Value.Trim()
            ?? throw new Unsupported("portal");
        var qr = Value("UrlQrCodeHomologacao");
        if (!Uri.TryCreate(qr,UriKind.Absolute,out var url) || url.Scheme is not ("http" or "https") ||
            url.Query != "" || url.Fragment != "") throw new Unsupported("portal");
        return (qr,Value("UrlChaveHomologacao"));
    }
}
