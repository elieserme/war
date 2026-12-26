using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> PrintServiceOrderPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            caller.RequireStoreAccess(order.GetGuid("storeId"));
            if (!OrderSpec.Hooks.CanSee(caller, order))
                throw ProblemException.NotFound();
            await OrderSpec.Hooks.PreloadAsync(conn, null, caller, [order], token);

            var company = await ContractsEndpoints.LoadCompanyAsync(conn, caller, token);
            var store = await ContractsEndpoints.LoadStoreAsync(conn, caller, order.GetGuid("storeId"), token);

            var partner = await ContractsEndpoints.LoadPartnerAsync(conn, caller, order.GetGuid("customerId"), token);
            var phone = order.GetString("contactPhone");
            if (string.IsNullOrWhiteSpace(phone)) phone = partner?.Phone ?? partner?.Mobile ?? phone;
            var customer = partner?.ToJson(phone);

            var eqSpec = OrderSpec.Children[0];
            var eqList = new List<string>(order.Children[0].Count);
            foreach (var row in order.Children[0])
            {
                var parts = new List<string>(3);
                foreach (var fn in new[] { "equipmentType", "brand", "model" })
                {
                    if (row.Get(eqSpec, fn) is string s && !string.IsNullOrWhiteSpace(s))
                        parts.Add(s.Trim());
                }
                var equipment = string.Join(" ", parts);
                var marks = new List<string>(2);
                if (row.Get(eqSpec, "serialNumber") is string sn && !string.IsNullOrWhiteSpace(sn))
                    marks.Add("série " + sn.Trim());
                if (row.Get(eqSpec, "imei") is string im && !string.IsNullOrWhiteSpace(im))
                    marks.Add("IMEI " + im.Trim());
                if (marks.Count > 0)
                    equipment += " (" + string.Join(", ", marks) + ")";
                eqList.Add(equipment);
            }

            var total = order.GetDecimal("total");
            var totalInWords = InWords.Of(total);
            var extraValues = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["os.numero"] = order.GetString("code") ?? string.Empty,
                ["os.abertura"] = order.GetInstant("openedAt") is { } oa ? oa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : string.Empty,
                ["os.previsao"] = order.GetInstant("promisedAt") is { } pa ? pa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["os.problema"] = order.GetString("reportedIssue") ?? string.Empty,
                ["os.equipamentos"] = string.Join("; ", eqList),
                ["os.garantia_dias"] = ((int)(order.Get("warrantyDays") ?? 90)).ToString(CultureInfo.InvariantCulture),
                ["os.total"] = ContractsEndpoints.FormatMoneyPtBr(total),
                ["os.total_extenso"] = totalInWords
            };

            var contract = await ContractsEndpoints.BuildPrintContractAsync(
                conn, caller, ContractsEndpoints.KindServiceOrder, company, store, partner, extraValues, token);

            return new JsonObject
            {
                ["company"] = company?.ToJson(),
                ["store"] = store?.ToJson(),
                ["customer"] = customer,
                ["order"] = GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices),
                ["totalInWords"] = totalInWords,
                ["contract"] = contract
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }
}
