using System.Text.Json.Nodes;

namespace Decisao.Api.Features.PaymentTerms;

public sealed record PaymentTermResponse(Guid Id, string Name, JsonNode Installments, bool Active);
