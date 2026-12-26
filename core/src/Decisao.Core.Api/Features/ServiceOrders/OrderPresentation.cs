using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.ServiceOrders;

internal sealed record ServiceOrderPreload(JsonArray History, JsonArray Payments);

public static partial class ServiceOrdersEndpoints
{
    internal static async Task<IResult> ReturnPresentedAsync(HttpContext ctx, DbSession db, CallerContext caller, Guid id, CancellationToken ct)
    {
        var saved = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var found = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();
            await OrderSpec.Hooks.PreloadAsync(conn, null, caller, [found], token);
            return found;
        }, ct);

        return GenericCrudEngine.WriteRecordResult(caller, saved, ctx.RequestServices);
    }

    private sealed partial class ServiceOrderHooks
    {
        public async Task PreloadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CallerContext caller, List<CrudRecord> records, CancellationToken ct)
        {
            if (records.Count == 0) return;
            var ids = records.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToArray();
            if (ids.Length == 0) return;

            var histMap = new Dictionary<Guid, JsonArray>(ids.Length);
            var payMap = new Dictionary<Guid, JsonArray>(ids.Length);

            {
                var hCmd = conn.Sql("""
                    select id, created_at, created_by, service_order_id, from_status, to_status, notes, changed_at
                    from active_service_order_status_history
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and service_order_id = any($3)
                    order by service_order_id, changed_at, id
                    """, tx);
                await using var r = await hCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, ids], cancellationToken: ct);
                while (await r.ReadAsync(ct))
                {
                    var oid = r.GetGuid(3);
                    if (!histMap.TryGetValue(oid, out var arr)) histMap[oid] = arr = [];
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["createdAt"] = r.GetFieldValue<DateTimeOffset>(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["createdBy"] = r.IsDBNull(2) ? null : r.GetGuid(2).ToString(),
                        ["serviceOrderId"] = oid.ToString(),
                        ["fromStatus"] = r.IsDBNull(4) ? null : r.GetString(4),
                        ["toStatus"] = r.GetString(5),
                        ["notes"] = r.IsDBNull(6) ? null : r.GetString(6),
                        ["changedAt"] = r.GetFieldValue<DateTimeOffset>(7).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
                    });
                }
            }

            {
                var pCmd = conn.Sql("""
                    select p.id, p.service_order_id, p.payment_method_id, m.name, m.kind,
                           p.amount, p.installments, p.received_amount, p.authorization_code,
                           p.card_brand, p.pix_txid, p.first_due_date, p.notes
                    from active_service_order_payment p
                    join active_payment_method m on m.company_uuid = p.company_uuid and m.id = p.payment_method_id
                    where p.tenant_id = $1 and p.company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and p.service_order_id = any($3)
                    order by p.service_order_id, p.id
                    """, tx);
                await using var r = await pCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, ids], cancellationToken: ct);
                while (await r.ReadAsync(ct))
                {
                    var oid = r.GetGuid(1);
                    if (!payMap.TryGetValue(oid, out var arr)) payMap[oid] = arr = [];
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["paymentMethodId"] = r.GetGuid(2).ToString(),
                        ["paymentMethodName"] = r.GetString(3),
                        ["paymentMethodKind"] = r.GetString(4),
                        ["amount"] = FinanceLedgerService.Scale2(r.GetDecimal(5)).ToString("F2", CultureInfo.InvariantCulture),
                        ["installments"] = r.GetInt16(6),
                        ["receivedAmount"] = r.IsDBNull(7) ? null : FinanceLedgerService.Scale2(r.GetDecimal(7)).ToString("F2", CultureInfo.InvariantCulture),
                        ["authorizationCode"] = r.IsDBNull(8) ? null : r.GetString(8),
                        ["cardBrand"] = r.IsDBNull(9) ? null : r.GetString(9),
                        ["pixTxid"] = r.IsDBNull(10) ? null : r.GetString(10),
                        ["firstDueDate"] = r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ["notes"] = r.IsDBNull(12) ? null : r.GetString(12)
                    });
                }
            }

            foreach (var rec in records)
            {
                if (!rec.Id.HasValue) continue;
                rec.Preloaded = new ServiceOrderPreload(
                    histMap.TryGetValue(rec.Id.Value, out var h) ? h : [],
                    payMap.TryGetValue(rec.Id.Value, out var p) ? p : []);
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services)
        {
            var images = services.GetService<ImageService>();
            var custPath = record.GetString("customerSignaturePath");
            var techPath = record.GetString("technicianSignaturePath");
            view["customerSignatureUrl"] = string.IsNullOrWhiteSpace(custPath) ? null : images?.UrlOf(custPath);
            view["technicianSignatureUrl"] = string.IsNullOrWhiteSpace(techPath) ? null : images?.UrlOf(techPath);
            view["overdue"] = IsOverdue(record.GetInstant("promisedAt"), record.GetString("status"));

            var pre = record.Preloaded as ServiceOrderPreload;
            view["history"] = pre?.History.DeepClone() ?? new JsonArray();
            view["payments"] = pre?.Payments.DeepClone() ?? new JsonArray();
        }

        public void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services)
        {
            var images = services?.GetService<ImageService>();
            var custPath = record.GetString("customerSignaturePath");
            var techPath = record.GetString("technicianSignaturePath");

            if (string.IsNullOrWhiteSpace(custPath) || images is null)
                writer.WriteNull("customerSignatureUrl");
            else
                writer.WriteString("customerSignatureUrl", images.UrlOf(custPath));

            if (string.IsNullOrWhiteSpace(techPath) || images is null)
                writer.WriteNull("technicianSignatureUrl");
            else
                writer.WriteString("technicianSignatureUrl", images.UrlOf(techPath));

            writer.WriteBoolean("overdue", IsOverdue(record.GetInstant("promisedAt"), record.GetString("status")));

            var pre = record.Preloaded as ServiceOrderPreload;
            writer.WritePropertyName("history");
            if (pre is not null) pre.History.WriteTo(writer);
            else { writer.WriteStartArray(); writer.WriteEndArray(); }

            writer.WritePropertyName("payments");
            if (pre is not null) pre.Payments.WriteTo(writer);
            else { writer.WriteStartArray(); writer.WriteEndArray(); }
        }
    }
}
