using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Signing;

namespace Decisao.Core.FiscalWorker.Services;

public static class LocalNfceSigner
{
    private static readonly Lazy<XmlSchemaSet> Schemas = new(Compile);
    private const string Ns = "http://www.portalfiscal.inf.br/nfe";

    public static SigningResult Sign(SigningJob job, string? encodedKey, string? rootsPath, string? crlDirectory)
    {
        var key = new byte[32];
        byte[] bundle = [], input = [], output = [];
        try
        {
            if (!Convert.TryFromBase64String(encodedKey ?? "", key, out var length) || length != key.Length ||
                string.IsNullOrEmpty(rootsPath) || string.IsNullOrEmpty(crlDirectory))
                return new(null, null, "fiscal_keyring_unavailable");
            var sealer = new SecretSealer(key);
            bundle = sealer.UnsealBytes(job.Certificate, job.CertificateContext());
            input = sealer.UnsealBytes(job.Document, job.InputContext());
            using var cert = X509CertificateLoader.LoadPkcs12(bundle, (string?)null, X509KeyStorageFlags.EphemeralKeySet);
            if (cert.GetCertHashString(HashAlgorithmName.SHA256) != job.Fingerprint ||
                !FiscalTrust.Trusted(cert, rootsPath, crlDirectory, DateTime.UtcNow))
                return new(null, null, "certificate_untrusted");

            var xml = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(input), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2000000 });
            xml.Load(reader);
            var root = xml.DocumentElement!;
            var info = root["infNFe", Ns];
            var ide = info?["ide", Ns];
            if (root.LocalName != "NFe" || root.NamespaceURI != Ns || info == null ||
                info["emit", Ns]?["CNPJ", Ns]?.InnerText != job.Cnpj || ide?["tpAmb", Ns]?.InnerText != "2" ||
                ide["mod", Ns]?.InnerText != "65" || ide["tpEmis", Ns]?.InnerText != "1" || ide["cUF", Ns]?.InnerText != "35")
                return new(null, null, "invalid_document");

            using var rsa = cert.GetRSAPrivateKey() ?? throw new CryptographicException();
            var signature = new SignedXml(xml) { SigningKey = rsa };
            // The local NF-e 4.00 signature profile fixes the XMLDSig algorithms.
            signature.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA1Url;
            var reference = new Reference("#" + info.GetAttribute("Id")) { DigestMethod = SignedXml.XmlDsigSHA1Url };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            reference.AddTransform(new XmlDsigC14NTransform());
            signature.AddReference(reference);
            signature.KeyInfo.AddClause(new KeyInfoX509Data(cert));
            signature.ComputeSignature();
            root.AppendChild(xml.ImportNode(signature.GetXml(), true));
            output = Encoding.UTF8.GetBytes(xml.OuterXml);
            using var validation = XmlReader.Create(new MemoryStream(output), new XmlReaderSettings
            {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, ValidationType = ValidationType.Schema,
                Schemas = Schemas.Value
            });
            var persisted = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            persisted.Load(validation);
            var check = new SignedXml(persisted);
            check.LoadXml((XmlElement)persisted.DocumentElement!.LastChild!);
            if (!check.CheckSignature(cert, true)) throw new CryptographicException();
            var digest = Convert.ToHexString(SHA256.HashData(output));
            var aad = SigningJob.OutputContext(job.TenantId, job.CompanyId, job.StoreId, job.DocumentId,
                job.EventId, job.Fingerprint, digest);
            return new(digest, sealer.SealBytes(output, aad), null);
        }
        catch (Exception e) when (e is XmlException or XmlSchemaException)
        {
            return new(null, null, "invalid_document");
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or
            Org.BouncyCastle.Security.GeneralSecurityException or ArgumentException)
        {
            return new(null, null, "certificate_untrusted");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(bundle);
            CryptographicOperations.ZeroMemory(input);
            CryptographicOperations.ZeroMemory(output);
        }
    }

    private static XmlSchemaSet Compile()
    {
        var assembly = typeof(Unimake.Business.DFe.Xml.NFe.NFe).Assembly;
        var loaded = new Dictionary<string, XmlSchema>();
        XmlSchema Read(string file)
        {
            if (loaded.TryGetValue(file, out var prior)) return prior;
            if (Path.GetFileName(file) != file || !file.EndsWith(".xsd", StringComparison.Ordinal))
                throw new XmlSchemaException();
            using var stream = assembly.GetManifestResourceStream("Unimake.Business.DFe.Xml.Schemas.NFe." + file)
                ?? throw new XmlSchemaException();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
                { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit });
            var schema = XmlSchema.Read(reader, null)!;
            loaded.Add(file, schema);
            foreach (XmlSchemaExternal dependency in schema.Includes)
                dependency.Schema = Read(dependency.SchemaLocation!);
            return schema;
        }
        var set = new XmlSchemaSet { XmlResolver = null };
        set.Add(Read("nfe_v4.00.xsd"));
        set.Compile();
        return set;
    }
}
