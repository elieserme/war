using System.Xml;
using System.Xml.Schema;

namespace Decisao.Nfce;

// Isolate the provider and never resolve schema locations from a document or network.
internal static class NfeSchemas
{
    private static readonly Lazy<XmlSchemaSet> Schemas = new(() => Compile("nfe_v4.00.xsd"));
    private static readonly Lazy<XmlSchemaSet> Invalidation = new(() => Compile("inutNFe_v4.00.xsd"));
    public static void ValidateInvalidation(string xml) => Validate(xml,Invalidation.Value,"inutNFe");
    private static readonly Lazy<XmlSchemaSet> Events = new(() => Compile("envEvento_v1.00.xsd"));
    private static readonly Lazy<XmlSchemaSet> Cancel = new(() => Compile("e110111_v1.00.xsd"));

    private static readonly Lazy<XmlSchemaSet> Correction = new(() => Compile("e110110_v1.00.xsd"));

    internal static string Conditions => Correction.Value.Schemas().Cast<XmlSchema>()
        .SelectMany(s => s.Items.OfType<XmlSchemaElement>())
        .SelectMany(e => ((XmlSchemaComplexType)e.ElementSchemaType!).ContentTypeParticle is XmlSchemaSequence seq
            ? seq.Items.OfType<XmlSchemaElement>() : Enumerable.Empty<XmlSchemaElement>())
        .Where(e => e.Name == "xCondUso")
        .SelectMany(e => ((XmlSchemaSimpleTypeRestriction)((XmlSchemaSimpleType)e.ElementSchemaType!).Content!).Facets.OfType<XmlSchemaEnumerationFacet>())
        .Select(e => e.Value!).First(v => v.StartsWith("A Carta de Correcao ",StringComparison.Ordinal));

    internal static void ValidateCorrection(string envelope,string detail)
    {
        Validate(detail,Correction.Value,"detEvento");
        Validate(envelope,Events.Value,"envEvento");
    }

    private static readonly Lazy<XmlSchemaSet> NationalDps = new(() => Compile("DPS_v1.02.xsd","NFSe.NACIONAL.1.02"));

    private static readonly Lazy<XmlSchemaSet> NationalRequest = new(() => Compile("pedRegEvento_v1.02.xsd","NFSe.NACIONAL.1.02"));
    internal static void ValidateNationalRequest(string xml) =>
        Validate(xml,NationalRequest.Value,"pedRegEvento","http://www.sped.fazenda.gov.br/nfse");

    internal static void ValidateDps(string xml) =>
        Validate(xml,NationalDps.Value,"DPS","http://www.sped.fazenda.gov.br/nfse");

    private static XmlSchemaSet Compile(string schemaFile,string group = "NFe")
    {
        var assembly = typeof(Unimake.Business.DFe.Xml.NFe.NFe).Assembly;
        var loaded = new Dictionary<string,XmlSchema>();
        XmlSchema Read(string file)
        {
            if (loaded.TryGetValue(file,out var prior)) return prior;
            if (!file.EndsWith(".xsd",StringComparison.Ordinal) || file.Contains('/') || file.Contains('\\'))
                throw new XmlSchemaException("Invalid schema resource");
            using var stream = assembly.GetManifestResourceStream("Unimake.Business.DFe.Xml.Schemas." + group + "." + file)
                ?? throw new XmlSchemaException("Missing schema " + file);
            using var reader = XmlReader.Create(stream,new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit });
            var schema = XmlSchema.Read(reader,null)!;
            loaded.Add(file,schema);
            foreach (XmlSchemaExternal dependency in schema.Includes)
                dependency.Schema = Read(dependency.SchemaLocation!);
            return schema;
        }
        var set = new XmlSchemaSet { XmlResolver = null };
        set.Add(Read(schemaFile));
        set.Compile();
        return set;
    }

    public static void Validate(string xml) => Validate(xml,Schemas.Value,"NFe");

    public static void ValidateCancellation(string envelope,string detail)
    {
        Validate(detail,Cancel.Value,"detEvento");
        Validate(envelope,Events.Value,"envEvento");
    }

    private static void Validate(string xml,XmlSchemaSet schemas,string root,string ns = "http://www.portalfiscal.inf.br/nfe")
    {
        var settings = new XmlReaderSettings { Schemas = schemas, ValidationType = ValidationType.Schema,
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit };
        using var reader = XmlReader.Create(new StringReader(xml),settings);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != root ||
            reader.NamespaceURI != ns) throw new XmlSchemaException("Unexpected root");
        while (reader.Read()) { }
    }
}
