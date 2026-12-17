using System.Xml;
using System.Xml.Schema;

namespace Decisao.Api.Fiscal.NFe;

// Isolate the provider and never resolve schema locations from a document or network.
internal static class NfeSchemas
{
    private static readonly Lazy<XmlSchemaSet> Schemas = new(Compile);

    private static XmlSchemaSet Compile()
    {
        var assembly = typeof(Unimake.Business.DFe.Xml.NFe.NFe).Assembly;
        var loaded = new Dictionary<string,XmlSchema>();
        XmlSchema Read(string file)
        {
            if (loaded.TryGetValue(file,out var prior)) return prior;
            if (!file.EndsWith(".xsd",StringComparison.Ordinal) || file.Contains('/') || file.Contains('\\'))
                throw new XmlSchemaException("Invalid schema resource");
            using var stream = assembly.GetManifestResourceStream("Unimake.Business.DFe.Xml.Schemas.NFe." + file)
                ?? throw new XmlSchemaException("Missing schema " + file);
            using var reader = XmlReader.Create(stream,new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit });
            var schema = XmlSchema.Read(reader,null)!;
            loaded.Add(file,schema);
            foreach (XmlSchemaExternal dependency in schema.Includes)
                dependency.Schema = Read(dependency.SchemaLocation!);
            return schema;
        }
        var set = new XmlSchemaSet { XmlResolver = null };
        set.Add(Read("nfe_v4.00.xsd"));
        set.Compile();
        return set;
    }

    public static void Validate(string xml)
    {
        var settings = new XmlReaderSettings { Schemas = Schemas.Value, ValidationType = ValidationType.Schema,
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit };
        using var reader = XmlReader.Create(new StringReader(xml),settings);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "NFe" ||
            reader.NamespaceURI != "http://www.portalfiscal.inf.br/nfe") throw new XmlSchemaException("Unexpected root");
        while (reader.Read()) { }
    }
}
