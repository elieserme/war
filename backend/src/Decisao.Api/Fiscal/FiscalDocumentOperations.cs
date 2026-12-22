using Decisao.Domain.Commercial;
using static Decisao.Domain.Fiscal.FiscalCertificate;
using Decisao.Nfce;
using System.Xml.Schema;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Xml;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal abstract class FiscalDocumentOperations(FiscalContext context) : FiscalService(context)
{
    /// <summary>Identifies numbers unavailable for invalidation.</summary>
    protected Task<bool> BlockedNumber(Guid store,NumberReservation ticket) =>
        Rows<NumberInvalidation>(store).AnyAsync(x => x.SeriesId == ticket.SeriesId &&
            x.First <= ticket.Number && x.Last >= ticket.Number,Ct);
    /// <summary>Projects a fiscal document for list and detail responses.</summary>
    protected static object Summary(LocalDocument d) => new { d.Id, d.Model, d.SaleId, d.Status, d.Revision,
        d.Digest, d.Protocol, d.CreatedAt, simulation = true };

    /// <summary>Serializes fiscal capture with changes to the commercial source.</summary>
    protected Task CommercialLock() => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({CompanyId.ToString()}, 73))",Ct);
    /// <summary>Selects commercial records eligible for fiscal capture.</summary>
    protected IQueryable<Sale> Sources(Guid store) => db.Set<Sale>().Where(x => x.TenantId == Tenant &&
        x.CompanyId == CompanyId && x.StoreId == store);

    /// <summary>Limits the fiscal source query to authorized sales.</summary>
    protected IQueryable<Sale> VisibleSales(Guid store)
    {
        var all = can("sales.view_all");
        return Sources(store).Where(s => all || s.SellerId == db.Scope.ActorId);
    }
    /// <summary>Records a fiscal state transition and its optional reason.</summary>
    protected void Record(LocalDocument d, Guid id, string action, string request, string? reason = null)
    {
        db.Add(new DocumentEvent { Id = id, TenantId = Tenant, CompanyId = CompanyId, StoreId = d.StoreId,
            ActorId = db.Scope.ActorId, Revision = ++d.Revision, DocumentId = d.Id, Action = action,
            Request = request, Reason = reason, Status = d.Status, Protocol = d.Protocol });
    }

    /// <summary>Computes the identifier used to compare document content on replay.</summary>
    protected static string Digest(string xml) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));

    /// <summary>Signs the simulated document or associated event with the issuer's credential.</summary>
    protected Task<IResult?> Sign(LocalDocument d,Action<X509Certificate2,RSA>? signEvent = null)
    {
        var cnpj = JsonSerializer.Deserialize<JsonElement>(d.Snapshot).GetProperty("issuer").GetProperty("cnpj").GetString()!;
        return WithCertificate(d.StoreId,cnpj,(cert,key) =>
        {
            if (signEvent != null)
            {
                signEvent(cert,key);
                return null;
            }
            if (d.Category == "return" || JsonSerializer.Deserialize<DocumentInput>(d.Request,Wire)!.Nfe != null)
            {
                d.SignedXml = http.RequestServices.GetRequiredService<INfeWriter>().Write(d,cert,key);
                d.Digest = Digest(d.SignedXml);
                return null;
            }
            var xml = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            var root = xml.CreateElement("Simulation");
            root.SetAttribute("purpose","TEST_ONLY");
            root.SetAttribute("document",d.Id.ToString());
            xml.AppendChild(root);
            var snapshot = xml.CreateElement("Snapshot");
            snapshot.InnerText = d.Snapshot;
            root.AppendChild(snapshot);
            var signature = new SignedXml(xml) { SigningKey = key };
            signature.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
            var reference = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA256Url };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            signature.AddReference(reference);
            signature.KeyInfo.AddClause(new KeyInfoX509Data(cert));
            signature.ComputeSignature();
            root.AppendChild(xml.ImportNode(signature.GetXml(),true));
            var check = new SignedXml(xml);
            check.LoadXml((XmlElement)root.LastChild!);
            if (!check.CheckSignature(cert,true)) return Error(409,"signature_failed");
            d.SignedXml = xml.OuterXml;
            d.Digest = Digest(d.SignedXml);
            return null;
        });
    }

    /// <summary>Limits certificate and key access to the supplied signing operation.</summary>
    protected async Task<IResult?> WithCertificate(Guid store,string cnpj,Func<X509Certificate2,RSA,IResult?> sign)
    {
        var credential = await Rows<SigningCredential>(store).SingleOrDefaultAsync(Ct);
        var checkedAt = UtcNow;
        if (credential == null || credential.ValidFrom > checkedAt || credential.ValidUntil <= checkedAt)
            return Error(409,"certificate_required");
        var keys = http.RequestServices.GetKeyedService<IDataProtectionProvider>("fiscal");
        if (keys == null) return Error(503,"fiscal_keyring_unavailable");
        try
        {
            var protector = keys.CreateProtector("Decisao.Fiscal.A1.v1",Tenant.ToString(),CompanyId.ToString(),store.ToString(),cnpj);
            var bytes = protector.Unprotect(credential.ProtectedBundle);
            try
            {
                using var cert = X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.EphemeralKeySet);
                if (cert.GetCertHashString(HashAlgorithmName.SHA256) != credential.Fingerprint || Holder(cert) != cnpj)
                    return Error(409,"certificate_mismatch");
                using var key = cert.GetRSAPrivateKey();
                if (key == null) return Error(409,"certificate_required");
                return sign(cert,key);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Unsupported ex) { return Error(422,"unsupported_nfe_" + ex.Message); }
        catch (XmlSchemaException) { return Error(422,"nfe_schema_invalid"); }
        catch (XmlException) { return Error(422,"nfe_xml_invalid"); }
        catch (CryptographicException) { return Error(409,"signing_failed"); }
    }
}
