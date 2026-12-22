using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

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
    [property: JsonPropertyName("sortOrder")] int SortOrder);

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

        group.MapGet("/plans", ListPublicPlansAsync)
            .WithSummary("List public active subscription plans");

        group.MapGet("/subscription", GetSubscriptionAsync)
            .WithSummary("Get current company subscription, plan limits, and usage");

        group.MapGet("/invoices", ListInvoicesAsync)
            .WithSummary("List billing invoices for the current company");
    }

    private static async Task<IResult> ListPublicPlansAsync(DbSession db, CancellationToken ct)
    {
        var plans = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                       active, public, is_default, sort_order
                from plan
                where active = true and public = true
                order by sort_order asc, price asc
                """, conn);
            var list = new List<BillingPlanResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(ReadPlan(r));
            return list.ToArray();
        }, ct);

        return Results.Json(plans, AppJsonContext.Default.BillingPlanResponseArray);
    }

    private static async Task<IResult> GetSubscriptionAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var sub = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select s.created_at, s.status, s.trial_ends_at, s.period_start, s.period_end,
                       s.last_paid_at, s.discount_percent, s.discount_until,
                       p.id, p.code, p.name, p.description, p.price, p.max_users, p.max_stores,
                       p.max_fiscal_documents, p.active, p.public, p.is_default, p.sort_order
                from subscription s
                join plan p on p.id = s.plan_id
                where s.company_id = $1
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);

            BillingSubscriptionResponse? result = null;
            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                if (await r.ReadAsync(token))
                {
                    var plan = new BillingPlanResponse(
                        r.GetGuid(8).ToString(),
                        r.GetString(9),
                        r.GetString(10),
                        r.IsDBNull(11) ? null : r.GetString(11),
                        r.GetDecimal(12),
                        r.IsDBNull(13) ? null : r.GetInt32(13),
                        r.IsDBNull(14) ? null : r.GetInt32(14),
                        r.IsDBNull(15) ? null : r.GetInt32(15),
                        r.GetBoolean(16),
                        r.GetBoolean(17),
                        r.GetBoolean(18),
                        r.GetInt32(19));

                    result = new BillingSubscriptionResponse(
                        CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(0)),
                        ReadOnly: r.GetString(1) == "read_only",
                        Status: r.GetString(1),
                        Plan: plan,
                        TrialEndsAt: r.IsDBNull(2) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(2)),
                        PeriodStart: r.IsDBNull(3) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(3)),
                        PeriodEnd: r.IsDBNull(4) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(4)),
                        LastPaidAt: r.IsDBNull(5) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                        DiscountPercent: r.IsDBNull(6) ? null : r.GetDecimal(6),
                        DiscountUntil: r.IsDBNull(7) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
                        Usage: new BillingUsageSummary(0, 0, 0));
                }
            }

            if (result is null)
                throw ProblemException.NotFound("Assinatura");

            // Usage counters for the company
            await using var usageCmd = new NpgsqlCommand("""
                select
                    (select count(*) from membership where tenant_id = public.core_tenant($1) and status = 'active' and deleted_at is null)
                    + (select count(*) from invitation where company_id = $1 and status = 'pending' and expires_at > now()),
                    (select count(*) from store where tenant_id = public.core_tenant($1) and deleted_at is null),
                    (select count(*) from fiscal_document where tenant_id = public.core_tenant($1) and deleted_at is null and created_at >= date_trunc('month', now()))
                """, conn);
            usageCmd.Parameters.AddWithValue(caller.CompanyId);
            await using var ur = await usageCmd.ExecuteReaderAsync(token);
            await ur.ReadAsync(token);
            return result with
            {
                Usage = new BillingUsageSummary(ur.GetInt64(0), ur.GetInt64(1), ur.GetInt64(2))
            };
        }, ct);

        return Results.Json(sub, AppJsonContext.Default.BillingSubscriptionResponse);
    }

    private static async Task<IResult> ListInvoicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var page = PageRequest.Parse(ctx.Request.Query);

        var (items, total) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cnt = new NpgsqlCommand("select count(*) from invoice where company_id = $1", conn);
            cnt.Parameters.AddWithValue(caller.CompanyId);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(token) ?? 0L);

            await using var cmd = new NpgsqlCommand("""
                select id, number, plan_id, period_start, period_end, amount, discount, credit_applied,
                       total, paid_amount, status, due_at, paid_at, payment_method, created_at
                from invoice
                where company_id = $1
                order by period_start desc, number desc
                limit $2 offset $3
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(page.Size);
            cmd.Parameters.AddWithValue(page.Offset);

            var list = new List<BillingInvoiceResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                list.Add(new BillingInvoiceResponse(
                    Id: r.GetGuid(0).ToString(),
                    Number: r.GetInt64(1),
                    PlanId: r.GetGuid(2).ToString(),
                    PeriodStart: FormatInstant(r.GetFieldValue<DateTimeOffset>(3)),
                    PeriodEnd: FormatInstant(r.GetFieldValue<DateTimeOffset>(4)),
                    Amount: r.GetDecimal(5),
                    Discount: r.GetDecimal(6),
                    CreditApplied: r.GetDecimal(7),
                    Total: r.GetDecimal(8),
                    PaidAmount: r.IsDBNull(9) ? null : r.GetDecimal(9),
                    Status: r.GetString(10),
                    DueAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
                    PaidAt: r.IsDBNull(12) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(12)),
                    PaymentMethod: r.IsDBNull(13) ? null : r.GetString(13),
                    CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(14))));
            }
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.BillingInvoiceResponseArray);
    }

    internal static BillingPlanResponse ReadPlan(NpgsqlDataReader r) => new(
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
