using System.Data.Common;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private const string InvoiceSelectColumns = """
        id, number, company_id, company_name, plan_id, period_start, period_end,
        amount, discount, credit_applied, total, refunded, paid_amount, status,
        due_at, paid_at, payment_method, mp_payment_id, pending_payment_id, note, created_at
        """;

    private sealed record InvoiceRow(
        Guid Id,
        long Number,
        string CompanyId,
        string CompanyName,
        Guid PlanId,
        DateTimeOffset PeriodStart,
        DateTimeOffset PeriodEnd,
        decimal Amount,
        decimal Discount,
        decimal CreditApplied,
        decimal Total,
        decimal Refunded,
        decimal? PaidAmount,
        string Status,
        DateTimeOffset DueAt,
        DateTimeOffset? PaidAt,
        string? PaymentMethod,
        string? MpPaymentId,
        string? PendingPaymentId,
        string? Note,
        DateTimeOffset CreatedAt);

    private static async Task<InvoiceRow?> FindInvoiceAsync(
        NpgsqlConnection conn,
        Guid id,
        string companyId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        const string select = $"""
            select {InvoiceSelectColumns}
            from invoice
            where id = $1 and company_id = $2
              and (tenant_id, company_uuid) = (
                  select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null)
            """;
        var sql = tx is null ? select : select + " for update";
        await using var r = await conn.Sql(sql, tx).ExecuteReaderAsync([id, companyId], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadInvoiceRow(r) : null;
    }

    private static InvoiceRow ReadInvoiceRow(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Number: r.GetInt64(1),
        CompanyId: r.GetString(2),
        CompanyName: r.GetString(3),
        PlanId: r.GetGuid(4),
        PeriodStart: r.GetFieldValue<DateTimeOffset>(5),
        PeriodEnd: r.GetFieldValue<DateTimeOffset>(6),
        Amount: r.GetDecimal(7),
        Discount: r.GetDecimal(8),
        CreditApplied: r.GetDecimal(9),
        Total: r.GetDecimal(10),
        Refunded: r.GetDecimal(11),
        PaidAmount: r.IsDBNull(12) ? null : r.GetDecimal(12),
        Status: r.GetString(13),
        DueAt: r.GetFieldValue<DateTimeOffset>(14),
        PaidAt: r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
        PaymentMethod: r.IsDBNull(16) ? null : r.GetString(16),
        MpPaymentId: r.IsDBNull(17) ? null : r.GetString(17),
        PendingPaymentId: r.IsDBNull(18) ? null : r.GetString(18),
        Note: r.IsDBNull(19) ? null : r.GetString(19),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(20));

    private static ProblemException InvoiceNotOpen(long number) =>
        ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");
}
