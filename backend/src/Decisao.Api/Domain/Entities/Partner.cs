// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Partner : AuditedEntity
{
    public string? Code { get; set; }
    public string PersonType { get; set; } = "";
    public string? Document { get; set; }
    public string Name { get; set; } = "";
    public string? TradeName { get; set; }
    public string? StateRegistration { get; set; }
    public string IeIndicator { get; set; } = "non_contributor";
    public string? MunicipalRegistration { get; set; }
    public DateOnly? BirthDate { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Mobile { get; set; }
    public string? Whatsapp { get; set; }
    public bool IsCustomer { get; set; } = true;
    public bool IsSupplier { get; set; }
    public decimal CreditLimit { get; set; }
    public Guid? DefaultPaymentTermId { get; set; }
    public string? Notes { get; set; }
    public List<string> Tags { get; set; } = [];
    public bool Active { get; set; } = true;
    public List<PartnerAddress> Addresses { get; set; } = [];
    public List<PartnerContact> Contacts { get; set; } = [];
}
