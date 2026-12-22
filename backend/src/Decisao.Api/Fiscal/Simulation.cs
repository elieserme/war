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

internal sealed partial class FiscalService
{
    /// <summary>Records a fiscal state transition and its optional reason.</summary>
    private void Record(LocalDocument d, Guid id, string action, string request, string? reason = null)
    {
        db.Add(new DocumentEvent { Id = id, TenantId = Tenant, CompanyId = CompanyId, StoreId = d.StoreId,
            ActorId = db.Scope.ActorId, Revision = ++d.Revision, DocumentId = d.Id, Action = action,
            Request = request, Reason = reason, Status = d.Status, Protocol = d.Protocol });
    }

    /// <summary>Computes the identifier used to compare document content on replay.</summary>
    private static string Digest(string xml) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));

    /// <summary>Signs the simulated document or associated event with the issuer's credential.</summary>
    private Task<IResult?> Sign(LocalDocument d,Action<X509Certificate2,RSA>? signEvent = null)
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
    private async Task<IResult?> WithCertificate(Guid store,string cnpj,Func<X509Certificate2,RSA,IResult?> sign)
    {
        var credential = await Rows<SigningCredential>(store).SingleOrDefaultAsync(Ct);
        if (credential == null || credential.ValidFrom > DateTime.UtcNow || credential.ValidUntil <= DateTime.UtcNow)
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

    /// <summary>Validates and records the next step of the local fiscal simulation.</summary>
    internal async Task<IResult> Advance(Guid store, Guid id, StepInput input)
    {
        if (await Check(store,input.Action is "cancel" or "abandon" ? "manage" : "issue") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.Reason?.Length > 500) return Error(422,"invalid_event");
        if (await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id,Ct) is not { } doc) return Missing();
        var request = JsonSerializer.Serialize(input,Wire);
        var prior = await Rows<DocumentEvent>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        if (prior != null) return prior.DocumentId == id && prior.ActorId == db.Scope.ActorId && prior.Request == request
            ? Results.Ok(Summary(doc)) : Error(409,"event_conflict");
        if (input.Action is "sign" or "submit" or "lose_response" or "reject")
        {
            await CommercialLock();
            if (!await Sources(store).AnyAsync(x => x.Id == doc.SaleId && x.Status == "completed" && x.ReturnedAmount == 0,Ct))
                return Error(409,"source_changed");
        }
        if (doc.Status is "queued" or "uncertain" or "authorized" &&
            (doc.SignedXml == null || doc.Digest != Digest(doc.SignedXml))) return Error(409,"archive_mismatch");
        // This local test double always accepts before losing the response. Lookup never submits again.
        switch (doc.Status,input.Action)
        {
            case ("requested","sign"):
                if (await Sign(doc) is { } failure) return failure;
                doc.Status = JsonSerializer.Deserialize<DocumentInput>(doc.Request,Wire)!.Nfe == null ? "queued" : "validated";
                break;
            case ("queued","lose_response"):
                doc.Status = "uncertain";
                break;
            case ("queued","submit") or ("uncertain","lookup"):
                doc.Protocol = "SIM-" + doc.Digest;
                doc.Status = "authorized";
                break;
            case ("queued","reject"):
            case ("authorized","cancel"):
            case ("requested" or "queued" or "validated","abandon"):
                if (doc.Status == "validated" && await Rows<FiscalDispatch>(store).AnyAsync(x => x.DocumentId == id,Ct))
                    return Error(409,"document_dispatched");
                if (doc.Status == "validated" && await Rows<FiscalReturn>(store).AnyAsync(x => x.OriginalId == id,Ct))
                    return Error(409,"document_referenced");
                if (string.IsNullOrWhiteSpace(input.Reason)) return Error(422,"reason_required");
                doc.Status = input.Action switch { "reject" => "rejected","cancel" => "cancelled",_ => "abandoned" };
                break;
            default: return Error(409,"invalid_document_transition");
        }
        Record(doc,input.Id,input.Action,request,input.Reason);
        return Results.Ok(Summary(doc));
    }
}
