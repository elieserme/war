using System.Xml.Linq;

namespace Decisao.Api.Fiscal.NFe;

internal static class Regions
{
    public static string Code(string state) => state switch
    {
        "RO" => "11", "AC" => "12", "AM" => "13", "RR" => "14", "PA" => "15", "AP" => "16", "TO" => "17",
        "MA" => "21", "PI" => "22", "CE" => "23", "RN" => "24", "PB" => "25", "PE" => "26", "AL" => "27",
        "SE" => "28", "BA" => "29", "MG" => "31", "ES" => "32", "RJ" => "33", "SP" => "35",
        "PR" => "41", "SC" => "42", "RS" => "43", "MS" => "50", "MT" => "51", "GO" => "52", "DF" => "53",
        _ => throw new Unsupported("state")
    };

    public static bool Matches(string state,string? municipality) => municipality is { Length: 7 }
        && municipality.All(char.IsAsciiDigit) && municipality.StartsWith(Code(state),StringComparison.Ordinal);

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

    public static (string Qr,string Lookup) Homologation(string state)
    {
        // Preserve the original SP endpoint for previously stored test requests.
        if (state == "SP") return ("https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode",
            "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta");
        var source = typeof(Unimake.Business.DFe.Xml.NFe.NFe).Assembly;
        using var resource = source.GetManifestResourceStream($"Unimake.Business.DFe.Servicos.Config.NFCe.{state}.xml")
            ?? throw new Unsupported("portal");
        var config = XDocument.Load(resource);
        string Value(string name) => config.Descendants(name).SingleOrDefault()?.Value.Trim()
            ?? throw new Unsupported("portal");
        var qr = Value("UrlQrCodeHomologacao");
        if (!Uri.TryCreate(qr,UriKind.Absolute,out var url) || url.Scheme is not ("http" or "https") ||
            url.Query != "" || url.Fragment != "") throw new Unsupported("portal");
        return (qr,Value("UrlChaveHomologacao"));
    }
}
