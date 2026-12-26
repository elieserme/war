using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec PaymentTermSpec = new()
    {
        Entity = "PaymentTerm",
        Table = "payment_term",
        Permission = "payment_terms",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("installments", "installments", ColumnKind.Json, Required: true),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name"],
        Hooks = new PaymentTermHooks()
    };

    private sealed class PaymentTermHooks : IResourceHooks
    {
        public Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var raw = record.GetString("installments");
            JsonNode? parsed = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try { parsed = JsonNode.Parse(raw); }
                catch (JsonException) { parsed = null; }
            }

            if (parsed is not JsonArray arr || arr.Count == 0)
                throw ProblemException.Invalid("installments", "Informe ao menos uma parcela.");

            var errors = new ValidationErrors();
            var normalized = new JsonArray();
            var sum = 0m;
            int? prevDays = null;

            for (var i = 0; i < arr.Count; i++)
            {
                var path = $"installments[{i}]";
                if (arr[i] is not JsonObject item)
                {
                    errors.Add(path, "Objeto inválido.");
                    continue;
                }

                int? days = null;
                if (item.TryGetPropertyValue("days", out var daysNode) && daysNode is JsonValue dv)
                {
                    if (dv.TryGetValue<int>(out var dInt))
                        days = dInt;
                    else if (dv.TryGetValue<string>(out var dStr) && int.TryParse(dStr.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var dParsed))
                        days = dParsed;
                }
                if (!days.HasValue || days.Value < 0)
                    errors.Add($"{path}.days", "Informe um número de dias válido (>= 0).");
                else if (prevDays.HasValue && days.Value <= prevDays.Value)
                    errors.Add($"{path}.days", "Os dias das parcelas devem ser crescentes.");
                else
                    prevDays = days.Value;

                decimal? percent = null;
                if (item.TryGetPropertyValue("percent", out var pctNode) && pctNode is JsonValue pv)
                {
                    if (pv.TryGetValue<decimal>(out var pDec))
                        percent = pDec;
                    else if (pv.TryGetValue<string>(out var pStr) && decimal.TryParse(pStr.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var pParsed))
                        percent = pParsed;
                }
                if (!percent.HasValue || percent.Value <= 0m)
                    errors.Add($"{path}.percent", "O percentual deve ser maior que 0.");
                else
                    sum += percent.Value;

                if (days.HasValue && percent.HasValue && percent.Value > 0m)
                {
                    var pctStr = percent.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                    normalized.Add((JsonNode)new JsonObject
                    {
                        ["days"] = days.Value,
                        ["percent"] = pctStr
                    });
                }
            }

            errors.ThrowIfAny();

            if (sum != 100m)
                throw ProblemException.Invalid("installments", $"A soma dos percentuais deve ser 100 (hoje {sum.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}).");

            record.Set("installments", normalized.ToJsonString());
            return Task.CompletedTask;
        }
    }
}
