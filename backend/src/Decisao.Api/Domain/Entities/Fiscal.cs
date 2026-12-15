using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>The OAuth token of the ACBr API, sealed, shared by the replicas (one row)</summary>
public sealed class AcbrToken
{
    public short Id { get; set; } = 1;
    public string AccessToken { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>What the ACBr API answered of a certificate A1 (the file and the password stay there)</summary>
public interface ICertificateHolder
{
    string? CertificateSubject { get; set; }
    string? CertificateCnpj { get; set; }
    string? CertificateIssuer { get; set; }
    string? CertificateSerial { get; set; }
    string? CertificateThumbprint { get; set; }
    DateTime? CertificateValidFrom { get; set; }
    DateTime? CertificateValidUntil { get; set; }
    DateTime? CertificateUploadedAt { get; set; }
    Guid? CertificateUploadedBy { get; set; }
}

/// <summary>The NFS-e part of the settings, of a company or of the platform</summary>
public interface INfseSettings
{
    bool NfseEnabled { get; set; }
    string NfseEnvironment { get; set; }
    string? NfseProvider { get; set; }
    List<string> NfseCityEnvironments { get; set; }
    List<string> NfseCityCredentials { get; set; }
    string? NfseNationalCode { get; set; }
    string? NfseMunicipalCode { get; set; }
    decimal? NfseIssRate { get; set; }
    short NfseSpecialRegime { get; set; }
}

/// <summary>The fiscal settings of a company (docs/11 §3): one row, made when first written</summary>
public sealed class FiscalSettings : TenantEntity, IAuditable, ICertificateHolder, INfseSettings
{
    public bool NfeEnabled { get; set; }
    public string NfeEnvironment { get; set; } = "homologacao";
    public short NfeSeries { get; set; } = 1;
    public int NfeNextNumberHomologacao { get; set; } = 1;
    public int NfeNextNumberProducao { get; set; } = 1;
    public string NfeOperationNature { get; set; } = "Venda de mercadoria";
    public string NfeCfopInternal { get; set; } = "5102";
    public string NfeCfopInterstate { get; set; } = "6102";
    public string? NfeAdditionalInfo { get; set; }
    public bool NfceEnabled { get; set; }
    public string NfceEnvironment { get; set; } = "homologacao";
    public short NfceSeries { get; set; } = 1;
    public int NfceNextNumberHomologacao { get; set; } = 1;
    public int NfceNextNumberProducao { get; set; } = 1;

    /// <summary>The id of the código de segurança of the SEFAZ (QR code version 2)</summary>
    public int? NfceCscId { get; set; }

    /// <summary>The código de segurança of the SEFAZ, sealed; never answered back</summary>
    public string? NfceCscSealed { get; set; }

    public bool NfseEnabled { get; set; }
    public string NfseEnvironment { get; set; } = "homologacao";
    public string? NfseProvider { get; set; }
    public List<string> NfseCityEnvironments { get; set; } = [];
    public List<string> NfseCityCredentials { get; set; } = [];
    public string? NfseNationalCode { get; set; }
    public string? NfseMunicipalCode { get; set; }
    public decimal? NfseIssRate { get; set; }
    public short NfseSpecialRegime { get; set; }

    /// <summary>The login of the prefecture, sealed; never answered back</summary>
    public string? NfsePrefectureSealed { get; set; }

    public string? CertificateSubject { get; set; }
    public string? CertificateCnpj { get; set; }
    public string? CertificateIssuer { get; set; }
    public string? CertificateSerial { get; set; }
    public string? CertificateThumbprint { get; set; }
    public DateTime? CertificateValidFrom { get; set; }
    public DateTime? CertificateValidUntil { get; set; }
    public DateTime? CertificateUploadedAt { get; set; }
    public Guid? CertificateUploadedBy { get; set; }

    /// <summary>The last warning of the expiry sent (30, 7, 1 or 0 days)</summary>
    public short? CertificateWarnedDays { get; set; }

    public DateTime? AcbrSyncedAt { get; set; }
    public DateTime? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>What a nota of a company and one of the platform share</summary>
public abstract class FiscalNote
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "nfse";
    public string Environment { get; set; } = "homologacao";
    public string Status { get; set; } = "pending";
    public string? AcbrId { get; set; }
    public string? Series { get; set; }
    public string? Number { get; set; }
    public string? AccessKey { get; set; }
    public string? VerificationCode { get; set; }
    public string? LinkUrl { get; set; }

    /// <summary>The QR code of an NFC-e (infNFeSupl), read from its XML: the coupon prints it (none on the platform's)</summary>
    public string? QrCode { get; set; }

    /// <summary>The address of the consultation of an NFC-e (infNFeSupl urlChave)</summary>
    public string? ConsultUrl { get; set; }

    /// <summary>
    /// What a PDV decided of an NFC-e issued off-line (docs/11 §14.6, JSON), or null: kept to send
    /// it again after a rejection with the same number and key (none on the platform's)
    /// </summary>
    public string? Contingency { get; set; }

    public string? CustomerName { get; set; }
    public decimal Amount { get; set; }

    /// <summary>The body sent to the ACBr API (JSON)</summary>
    public string Request { get; set; } = "{}";

    /// <summary>What the SEFAZ, the prefecture or the ACBr API said (JSON: codigo, descricao, correcao)</summary>
    public string Messages { get; set; } = "[]";

    public DateTime? IssuedAt { get; set; }
    public DateTime? AuthorizedAt { get; set; }
    public string? XmlPath { get; set; }
    public string? PdfPath { get; set; }
    public string? CancelReason { get; set; }
    public DateTime? CancelRequestedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateTime? NextCheckAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    /// <summary>When it was written</summary>
    public abstract DateTime Created { get; }

    /// <summary>The company it is of (the issuer), or the one it was issued to (the platform's)</summary>
    public abstract string Company { get; }

    public abstract bool Platform { get; }
    public abstract string Source { get; }
    public abstract Guid SourceRef { get; }
    public abstract string SourceLabel { get; }
}

/// <summary>An NFS-e of a service order, an NF-e of a sale or of the parts of an order, or an NFC-e of a sale (docs/11 §4)</summary>
public sealed class FiscalDocument : FiscalNote, ITenantEntity, IAuditable
{
    public string TenantId { get; set; } = "";
    public string SourceType { get; set; } = "";
    public Guid SourceId { get; set; }
    public string SourceCode { get; set; } = "";
    public DateTime? CreatedAt { get; set; }

    public override DateTime Created => CreatedAt ?? default;
    public override string Company => TenantId;
    public override bool Platform => false;
    public override string Source => SourceType;
    public override Guid SourceRef => SourceId;
    public override string SourceLabel => SourceCode;
}

/// <summary>A carta de correção of an NF-e or an inutilização of numbers (docs/11 §11.4)</summary>
public sealed class FiscalEvent : TenantEntity
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Environment { get; set; } = "homologacao";
    public Guid? DocumentId { get; set; }
    public short? Sequence { get; set; }

    /// <summary>55 (NF-e) or 65 (NFC-e): the numbering of an inutilização</summary>
    public short Model { get; set; } = 55;

    public short? Series { get; set; }
    public int? NumberStart { get; set; }
    public int? NumberEnd { get; set; }
    public short? Year { get; set; }
    public string Text { get; set; } = "";
    public string Status { get; set; } = "pending";
    public string? AcbrId { get; set; }
    public string? Protocol { get; set; }
    public string Messages { get; set; } = "[]";
    public string? XmlPath { get; set; }
    public string? PdfPath { get; set; }
    public DateTime? NextCheckAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>
/// A PDV that issues the NFC-e in contingência off-line (docs/11 §14.6): the install of the
/// desktop app (its id), with a series of its own, so the numbers it takes without the server
/// never clash with the ones of the API nor of another PDV
/// </summary>
public sealed class NfceStation : TenantEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public short Series { get; set; }
    public DateTime SeenAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
}

/// <summary>The issuer of the NFS-e of the subscriptions (docs/11 §8): decisao.net, one row</summary>
public sealed class PlatformFiscalSettings : ICertificateHolder, INfseSettings
{
    public short Id { get; set; } = 1;
    public string? Cnpj { get; set; }
    public string? LegalName { get; set; }
    public string? TradeName { get; set; }
    public string? MunicipalRegistration { get; set; }
    public string TaxRegime { get; set; } = "simples_nacional";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? ZipCode { get; set; }
    public string? Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string? City { get; set; }
    public string? CityIbgeCode { get; set; }
    public string? State { get; set; }
    public bool NfseEnabled { get; set; }
    public string NfseEnvironment { get; set; } = "homologacao";
    public string? NfseProvider { get; set; }
    public List<string> NfseCityEnvironments { get; set; } = [];
    public List<string> NfseCityCredentials { get; set; } = [];
    public string? NfseNationalCode { get; set; }
    public string? NfseMunicipalCode { get; set; }
    public decimal? NfseIssRate { get; set; }
    public short NfseSpecialRegime { get; set; }
    public string? NfseDescription { get; set; }
    public string? CertificateSubject { get; set; }
    public string? CertificateCnpj { get; set; }
    public string? CertificateIssuer { get; set; }
    public string? CertificateSerial { get; set; }
    public string? CertificateThumbprint { get; set; }
    public DateTime? CertificateValidFrom { get; set; }
    public DateTime? CertificateValidUntil { get; set; }
    public DateTime? CertificateUploadedAt { get; set; }
    public Guid? CertificateUploadedBy { get; set; }
    public DateTime? AcbrSyncedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>The NFS-e of a paid invoice, issued by decisao.net to the company</summary>
public sealed class PlatformFiscalDocument : FiscalNote
{
    public string CompanyId { get; set; } = "";
    public Guid InvoiceId { get; set; }
    public long InvoiceNumber { get; set; }
    public DateTime CreatedAt { get; set; }

    public override DateTime Created => CreatedAt;
    public override string Company => CompanyId;
    public override bool Platform => true;
    public override string Source => "invoice";
    public override Guid SourceRef => InvoiceId;
    public override string SourceLabel => InvoiceNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
