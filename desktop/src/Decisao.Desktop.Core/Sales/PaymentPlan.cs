using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Data;

namespace Decisao.Desktop.Core.Sales;

public sealed record TermPart(int Days, decimal Percent);
public sealed record PaymentTerm(string Id, string Name, TermPart[] Parts)
{
    public static List<PaymentTerm> Active(LocalDb db) =>
        db.Rows("SELECT json FROM payment_term WHERE active = 1 ORDER BY name, id",
            row => Read(Json.Parse(row.GetString(0)))).OfType<PaymentTerm>().ToList();

    public static PaymentTerm? Read(JsonNode data)
    {
        var rules = data.Array("installments");
        if (rules is not { Count: > 0 and <= 120 } || !Guid.TryParse(data.Str("id"), out _) ||
            string.IsNullOrWhiteSpace(data.Str("name"))) return null;
        var parts = new List<TermPart>();
        foreach (var rule in rules)
        {
            if (rule is not JsonObject || rule.Int("days", -1) is < 0 or > 36500 ||
                !decimal.TryParse(rule.Str("percent"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
                percent is <= 0 or > 100 || decimal.Round(percent, 4) != percent) return null;
            parts.Add(new TermPart(rule.Int("days"), percent));
        }
        return parts.Sum(x => x.Percent) == 100
            ? new PaymentTerm(data.Str("id"), data.Str("name"), parts.OrderBy(x => x.Days).ToArray()) : null;
    }

    public PaymentPlan? Review(SalePayment payment, DateOnly day)
    {
        var dues = new List<PlanDue>();
        decimal cumulative = 0;
        long prior = 0;
        foreach (var part in Parts)
        {
            cumulative += part.Percent;
            var target = (long)decimal.Round(payment.Amount * cumulative / 100, 0, MidpointRounding.AwayFromZero);
            if (target <= prior) return null;
            dues.Add(new PlanDue(day.AddDays(part.Days), target - prior));
            prior = target;
        }
        return prior == payment.Amount ? new PaymentPlan(Id, Name, payment.Id, day, dues.ToArray()) : null;
    }
}

public sealed record PlanDue(DateOnly Date, long Amount);
public sealed record PaymentPlan(string TermId, string Name, string PaymentId, DateOnly Day, PlanDue[] Dues)
{
    public static DateOnly IssueDate(DateTimeOffset at) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(at.UtcDateTime, "America/Sao_Paulo"));

    public JsonArray Schedule()
    {
        var rows = new JsonArray();
        foreach (var part in Dues)
            rows.Add(new JsonObject {
                ["paymentTermId"] = TermId, ["name"] = Name,
                ["dueDate"] = part.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["amount"] = SaleMath.MoneyText(part.Amount)
            });
        return rows;
    }
}
