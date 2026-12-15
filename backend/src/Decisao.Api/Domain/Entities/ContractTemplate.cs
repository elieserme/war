using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>The text of a contract a company personalized (04 §8.1): one per kind (sale, service_order)</summary>
public sealed class ContractTemplate : AuditedEntity
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
}
