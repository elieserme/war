using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.PaymentTerms;

public sealed class PaymentTermResource : CrudResource<PaymentTerm, PaymentTermRequest, PaymentTermResponse>
{
    public override string Route => "/v1/payment-terms";
    public override string Entity => "PaymentTerm";
    public override string Permission => "payment_terms";
    public override IReadOnlyList<string> Search => ["name"];

    protected override IEnumerable<ResourceField<PaymentTerm>> ListFields =>
    [
        ResourceField<PaymentTerm>.Of("name", e => e.Name),
        ResourceField<PaymentTerm>.Of("active", e => e.Active),
    ];

    public override PaymentTermResponse ToResponse(PaymentTerm e) =>
        new(e.Id, e.Name, JsonNode.Parse(e.Installments) ?? new JsonArray(), e.Active);

    /// <summary>Percents add to exactly 100 and days go up (04 §8); kept as [{days, percent}]</summary>
    public override void Apply(PaymentTermRequest r, PaymentTerm e, CrudContext context)
    {
        var list = TermInstallment.Of(r.Installments);
        var total = list.Sum(t => t.Percent ?? 0m);
        if (total != 100m)
        {
            throw Problem.Invalid("installments", $"A soma dos percentuais deve ser 100 (hoje {JsonConventions.Plain(total)}).").ToException();
        }
        for (var i = 1; i < list.Count; i++)
        {
            if (!(list[i].Days is { } d && (list[i - 1].Days is not { } before || d > before)))
            {
                throw Problem.Invalid($"installments[{i}].days", "Os prazos devem ser crescentes.").ToException();
            }
        }
        e.Name = r.Name!;
        e.Installments = new JsonArray(list.Select(t => (JsonNode)new JsonObject
        {
            ["days"] = t.Days,
            ["percent"] = t.Percent is { } p ? JsonConventions.Plain(p) : null,
        }).ToArray()).ToJsonString();
        e.Active = r.Active;
    }
}
