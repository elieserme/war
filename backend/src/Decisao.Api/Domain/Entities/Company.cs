// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Company : IAuditable
{
    public string Id { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public string LegalName { get; set; } = "";
    public string TradeName { get; set; } = "";
    public string TaxRegime { get; set; } = "simples_nacional";
    public string? StateRegistration { get; set; }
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
    public string Status { get; set; } = "active";
    public string? TermsVersion { get; set; }
    public string? LogoPath { get; set; }

    /// <summary>The inscrição municipal, of the NFS-e (11 §3)</summary>
    public string? MunicipalRegistration { get; set; }

    /// <summary>The main CNAE, 7 digits</summary>
    public string? Cnae { get; set; }

    public string? Website { get; set; }

    /// <summary>The choices of the company (Features/Companies/CompanySettings), JSONB</summary>
    public string Settings { get; set; } = "{}";
    public DateTime? LastAccessAt { get; set; }
    public short InactivityWarnings { get; set; }
    public DateTime? InactivityWarnedAt { get; set; }

    /// <summary>Blocked by the platform (status suspended): why and when (admin, docs/05)</summary>
    public string? BlockedReason { get; set; }

    public DateTime? BlockedAt { get; set; }
}
