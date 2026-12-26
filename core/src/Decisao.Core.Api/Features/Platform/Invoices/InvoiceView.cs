using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static JsonObject ReadInvoiceView(DbDataReader r)
    {
        var status = r.GetString(14);
        var total = r.GetDecimal(11);
        var refunded = r.GetDecimal(12);
        var paidAmount = r.IsDBNull(13) ? (decimal?)null : r.GetDecimal(13);
        var paid = paidAmount ?? total;
        var refundable = status == "paid" ? Math.Max(paid - refunded, 0m) : 0m;

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["number"] = r.GetInt64(1),
            ["companyId"] = r.GetString(2),
            ["companyName"] = r.GetString(3),
            ["plan"] = new JsonObject
            {
                ["id"] = r.GetGuid(4).ToString(),
                ["name"] = r.GetString(5)
            },
            ["periodStart"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
            ["periodEnd"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
            ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(8)),
            ["discount"] = PlatformShared.FormatMoney(r.GetDecimal(9)),
            ["creditApplied"] = PlatformShared.FormatMoney(r.GetDecimal(10)),
            ["total"] = PlatformShared.FormatMoney(total),
            ["refunded"] = PlatformShared.FormatMoney(refunded),
            ["refundable"] = PlatformShared.FormatMoney(refundable),
            ["paidAmount"] = PlatformShared.FormatMoney(paidAmount),
            ["status"] = status,
            ["dueAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(15)),
            ["paidAt"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16)),
            ["paymentMethod"] = r.IsDBNull(17) ? null : r.GetString(17),
            ["paymentId"] = r.IsDBNull(18) ? null : r.GetString(18),
            ["note"] = r.IsDBNull(19) ? null : r.GetString(19),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(20)),
            ["nfse"] = null
        };
    }

    public static async Task AttachNfseSummariesAsync(
        NpgsqlConnection conn,
        List<(Guid Id, JsonObject View)> invoices,
        CancellationToken ct)
    {
        if (invoices.Count == 0)
            return;

        var ids = invoices.Select(x => x.Id).ToArray();
        var latest = new Dictionary<Guid, JsonObject>();
        var cmd = conn.Sql("""
            select invoice_id, id, status, number, environment
            from platform_fiscal_document
            where invoice_id = any($1)
            order by created_at asc
            """);
        await using var r = await cmd.ExecuteReaderAsync([ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            latest[r.GetGuid(0)] = new JsonObject
            {
                ["id"] = r.GetGuid(1).ToString(),
                ["status"] = r.GetString(2),
                ["number"] = r.IsDBNull(3) ? null : r.GetString(3),
                ["environment"] = r.GetString(4)
            };
        }

        foreach (var (invId, view) in invoices)
        {
            if (latest.TryGetValue(invId, out var nfse))
                view["nfse"] = nfse.DeepClone();
        }
    }
}
