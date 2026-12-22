namespace Decisao.Domain.Fiscal;

// Normal authorization for model 55 only. Contingency and NFC-e have separate routing rules.
public sealed record NfeJurisdiction(string State,string Code,string Authorizer)
{
    private static readonly NfeJurisdiction[] Routes = [
        new("RO","11","SVRS"), new("AC","12","SVRS"), new("AM","13","AM"), new("RR","14","SVRS"),
        new("PA","15","SVRS"), new("AP","16","SVRS"), new("TO","17","SVRS"), new("MA","21","SVAN"),
        new("PI","22","SVRS"), new("CE","23","SVRS"), new("RN","24","SVRS"), new("PB","25","SVRS"),
        new("PE","26","PE"), new("AL","27","SVRS"), new("SE","28","SVRS"), new("BA","29","BA"),
        new("MG","31","MG"), new("ES","32","SVRS"), new("RJ","33","SVRS"), new("SP","35","SP"),
        new("PR","41","PR"), new("SC","42","SVRS"), new("RS","43","RS"), new("MS","50","MS"),
        new("MT","51","MT"), new("GO","52","GO"), new("DF","53","SVRS")
    ];

    /// <summary>Resolves the fiscal jurisdiction of the supplied state.</summary>
    public static NfeJurisdiction? Find(string state) => Routes.SingleOrDefault(x => x.State == state);

    /// <summary>Derives the issuing jurisdiction from the invoice access key.</summary>
    public static NfeJurisdiction? FromKey(string key) =>
        key is { Length:44 } && key.All(char.IsAsciiDigit) && key.Substring(20,2) == "55" && key[34] == '1'
            ? Routes.SingleOrDefault(x => key.StartsWith(x.Code,StringComparison.Ordinal)) : null;

    // Distinct service and opt-in even for an issuer that also dispatches model 55.
    /// <summary>Chooses the submission route for the jurisdiction and document model.</summary>
    public static NfeJurisdiction? DispatchRoute(string key) =>
        key is { Length:44 } && key.All(char.IsAsciiDigit) && key.StartsWith("35",StringComparison.Ordinal) &&
        key.Substring(20,2) == "65" && key[34] is '1' or '9' ? new("SP","35","SP65") : FromKey(key);

    public static IReadOnlyList<NfeJurisdiction> All { get; } = Array.AsReadOnly(Routes);
}
