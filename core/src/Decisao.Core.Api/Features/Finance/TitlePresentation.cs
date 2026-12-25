using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private sealed partial class TitleHooks
    {
        public void Filter(IQueryCollection query, SqlQueryBuilder where, ITenantContext caller)
        {
            var dueFrom = ParseDate(query["dueFrom"].FirstOrDefault(), "dueFrom");
            var dueTo = ParseDate(query["dueTo"].FirstOrDefault(), "dueTo");
            var overdue = string.Equals(query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

            if (dueFrom.HasValue || dueTo.HasValue || overdue)
            {
                where.Push(" and exists (select 1 from active_financial_installment fi where fi.company_uuid = financial_title.company_uuid and fi.title_id = financial_title.id");
                if (dueFrom.HasValue) where.Push(" and fi.due_date >= ").Bind(dueFrom.Value);
                if (dueTo.HasValue) where.Push(" and fi.due_date <= ").Bind(dueTo.Value);
                if (overdue) where.Push(" and fi.status in ('open', 'partial') and fi.due_date < ").Bind(TodayLocal());
                where.Push(")");
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view)
        {
            if (view["installments"] is not JsonArray arr) return;
            var today = TodayLocal();
            foreach (var node in arr)
            {
                if (node is not JsonObject item) continue;
                var amt = TryDec(item["amount"]);
                var paid = TryDec(item["paidAmount"]);
                var status = item["status"]?.GetValue<string>() ?? string.Empty;
                var dueStr = item["dueDate"]?.GetValue<string>();
                var isOverdue = status is ("open" or "partial")
                    && DateOnly.TryParseExact(dueStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
                    && due < today;
                item["remaining"] = Money(Math.Max(amt - paid - TryDec(item["creditedAmount"]), 0m));
                item["overdue"] = isOverdue;
            }

            static decimal TryDec(JsonNode? n)
            {
                if (n is not JsonValue jv) return 0m;
                if (jv.TryGetValue<decimal>(out var d)) return d;
                return jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
            }
        }

        public void WriteChildExtraProperties(ChildSpec child, ChildRow row, Utf8JsonWriter writer)
        {
            if (child.JsonName != "installments") return;
            var amt = row.Get(child, "amount") is decimal a ? a : 0m;
            var paid = row.Get(child, "paidAmount") is decimal p ? p : 0m;
            var status = row.Get(child, "status") as string ?? string.Empty;
            var overdue = status is ("open" or "partial") && row.Get(child, "dueDate") is DateOnly due && due < TodayLocal();
            writer.WriteString("remaining", Money(Math.Max(amt - paid - (row.Get(child, "creditedAmount") as decimal? ?? 0m), 0m)));
            writer.WriteBoolean("overdue", overdue);
        }
    }
}
