using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace Decisao.Domain.Fiscal;

public static class FiscalCertificate
{
    // ICP-Brasil identifies a legal entity with a SAN otherName.
    /// <summary>Extracts the holder identity used to match a certificate to the issuer.</summary>
    public static string? Holder(X509Certificate2 certificate)
    {
        if (certificate.Extensions["2.5.29.17"] is not { } san) return null;
        var tag = new Asn1Tag(TagClass.ContextSpecific,0,true);
        var names = new AsnReader(san.RawData,AsnEncodingRules.DER).ReadSequence();
        string? result = null;
        while (names.HasData)
        {
            if (names.PeekTag() != tag) { names.ReadEncodedValue(); continue; }
            var entry = names.ReadSequence(tag);
            if (entry.ReadObjectIdentifier() != "2.16.76.1.3.3") continue;
            if (result != null) return null;
            var value = entry.ReadSequence(tag);
            result = value.PeekTag().TagValue switch
            {
                4 => System.Text.Encoding.ASCII.GetString(value.ReadOctetString()),
                12 => value.ReadCharacterString(UniversalTagNumber.UTF8String),
                19 => value.ReadCharacterString(UniversalTagNumber.PrintableString),
                22 => value.ReadCharacterString(UniversalTagNumber.IA5String),
                _ => null
            };
            value.ThrowIfNotEmpty();
            entry.ThrowIfNotEmpty();
        }
        return result;
    }
}
