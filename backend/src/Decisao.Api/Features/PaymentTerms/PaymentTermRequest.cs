using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.PaymentTerms;

/// <summary>A payment term ('30/60/90', 03 §8)</summary>
[BodyName("entity")]
public sealed class PaymentTermRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Name { get; init; }

    /// <summary>[{days, percent}]: due days after the date, whose percents add to 100</summary>
    public JsonArray? Installments { get; init; }

    public bool Active { get; init; } = true;
}
