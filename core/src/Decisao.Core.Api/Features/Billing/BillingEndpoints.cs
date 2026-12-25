using System.Data.Common;
using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Billing;

public sealed record BillingPlanResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("price"), JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Price,
    [property: JsonPropertyName("maxUsers")] int? MaxUsers,
    [property: JsonPropertyName("maxStores")] int? MaxStores,
    [property: JsonPropertyName("maxFiscalDocuments")] int? MaxFiscalDocuments,
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("public")] bool Public,
    [property: JsonPropertyName("isDefault")] bool IsDefault,
    [property: JsonPropertyName("sortOrder")] int SortOrder,
    [property: JsonPropertyName("companies"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Companies = null);

public sealed record BillingUsageSummary(
    [property: JsonPropertyName("users")] long Users,
    [property: JsonPropertyName("stores")] long Stores,
    [property: JsonPropertyName("fiscalDocuments")] long FiscalDocuments);

public sealed record BillingSubscriptionResponse(
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("readOnly")] bool ReadOnly,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("plan")] BillingPlanResponse Plan,
    [property: JsonPropertyName("trialEndsAt")] string? TrialEndsAt,
    [property: JsonPropertyName("periodStart")] string? PeriodStart,
    [property: JsonPropertyName("periodEnd")] string? PeriodEnd,
    [property: JsonPropertyName("lastPaidAt")] string? LastPaidAt,
    [property: JsonPropertyName("discountPercent")] decimal? DiscountPercent,
    [property: JsonPropertyName("discountUntil")] string? DiscountUntil,
    [property: JsonPropertyName("usage")] BillingUsageSummary Usage);

public sealed record BillingInvoiceResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("number")] long Number,
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("periodStart")] string PeriodStart,
    [property: JsonPropertyName("periodEnd")] string PeriodEnd,
    [property: JsonPropertyName("amount")] decimal Amount,
    [property: JsonPropertyName("discount")] decimal Discount,
    [property: JsonPropertyName("creditApplied")] decimal CreditApplied,
    [property: JsonPropertyName("total")] decimal Total,
    [property: JsonPropertyName("paidAmount")] decimal? PaidAmount,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("dueAt")] string DueAt,
    [property: JsonPropertyName("paidAt")] string? PaidAt,
    [property: JsonPropertyName("paymentMethod")] string? PaymentMethod,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public static class BillingEndpoints
{
    public static void MapBillingEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/billing").WithTags("Billing");
        AnnualSeats.Map(group);

        group.MapGet("/plans", ListPublicPlansAsync)
            .WithSummary("List public active subscription plans");

        group.MapGet("/subscription", GetSubscriptionAsync)
            .WithSummary("Get current company subscription, plan limits, and usage");

        group.MapGet("/invoices", BillingParityEndpoints.ListInvoicesAsync)
            .WithSummary("List billing invoices for the current company");
    }

    private static async Task<IResult> ListPublicPlansAsync(DbSession db, CancellationToken ct)
    {
        var plans = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                       active, public, is_default, sort_order
                from plan
                where active = true and public = true
                order by sort_order asc, price asc
                """);
            var list = new List<BillingPlanResponse>();
            await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add(ReadPlan(r));
            return list.ToArray();
        }, ct);

        return Results.Json(plans, AppJsonContext.Default.BillingPlanResponseArray);
    }

    private static async Task<IResult> GetSubscriptionAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var sub = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            BillingParityEndpoints.BuildSubscriptionViewAsync(conn, caller.CompanyId, DateTimeOffset.UtcNow, token), ct);
        return Results.Json(sub, AppJsonContext.Default.JsonObject);
    }

    internal static BillingPlanResponse ReadPlan(DbDataReader r) => new(
        Id: r.GetGuid(0).ToString(),
        Code: r.GetString(1),
        Name: r.GetString(2),
        Description: r.IsDBNull(3) ? null : r.GetString(3),
        Price: r.GetDecimal(4),
        MaxUsers: r.IsDBNull(5) ? null : r.GetInt32(5),
        MaxStores: r.IsDBNull(6) ? null : r.GetInt32(6),
        MaxFiscalDocuments: r.IsDBNull(7) ? null : r.GetInt32(7),
        Active: r.GetBoolean(8),
        Public: r.GetBoolean(9),
        IsDefault: r.GetBoolean(10),
        SortOrder: r.GetInt32(11));

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
