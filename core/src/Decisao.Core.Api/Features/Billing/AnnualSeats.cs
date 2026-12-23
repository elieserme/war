using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

internal static partial class AnnualSeats
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/access", AccessAsync).WithSummary("Read monthly payment deadlines").Produces<JsonObject>();
        group.MapGet("/annual-seats/quote", OrderAsync).WithSummary("Quote remaining annual seat days").Produces<JsonObject>();
        group.MapPost("/annual-seats", OrderAsync).WithSummary("Confirm annual seats at the quoted price").Produces<JsonObject>();
        group.MapGet("/annual-seats/history", HistoryAsync).WithSummary("Read annual seat purchases and refunds").Produces<JsonObject>();
    }

    private static async Task<IResult> AccessAsync(HttpContext ctx, DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var result = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select min(i.due_at), now() from invoice i
                join subscription s on s.tenant_id=i.tenant_id and s.company_uuid=i.company_uuid
                where i.tenant_id=$1 and i.status='open' and not i.annual_seat
                """, conn);
            cmd.Parameters.AddWithValue(caller.TenantId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            await r.ReadAsync(token);
            var due = r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0);
            var now = r.GetFieldValue<DateTimeOffset>(1);
            var cutoff = due?.AddDays(settings.BillingGraceDays);
            return new JsonObject { ["status"] = caller.Access.ReadOnly || now >= cutoff ? "read_only" :
                now >= due ? "grace" : "current", ["dueAt"] = due, ["readOnlyAt"] = cutoff };
        }, ct);
        return Results.Text(result.ToJsonString(), "application/json");
    }

    private static async Task AuthorizeAsync(DbWriteTx tx, CallerContext caller, CancellationToken ct)
    {
        caller.Require("billing.manage");
        await using var cmd = tx.CreateCommand("""
            select s.company_uuid from subscription s
            join tenant t on t.id=s.tenant_id and s.company_id=t.billing_company_id
            where s.tenant_id=$1 and s.company_uuid=$2
              and not exists(select 1 from company c where c.tenant_id=$1 and c.deleted_at is null
                and not exists(select 1 from membership m where m.tenant_id=$1 and m.company_uuid=c.company_uuid
                    and m.user_id=$3 and m.deleted_at is null and m.is_owner and m.status='active'))
            for update of s
            """);
        OperationReceipt.Scope(cmd, caller);
        cmd.Parameters.AddWithValue(caller.UserId);
        if (!caller.Access.Owner || await cmd.ExecuteScalarAsync(ct) == null)
            throw ProblemException.Forbidden("forbidden", "Use a conta proprietária na empresa pagadora.");
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);
    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static ProblemException InvalidOrder() =>
        new(422, "invalid_seat_order", "Pedido inválido", "Confira a quantidade e o valor das vagas.");

    private static async Task<IResult> OrderAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var body = HttpMethods.IsPost(ctx.Request.Method) ? await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct) : null;
        var raw = body == null ? ctx.Request.Query["quantity"].ToString() : body["quantity"]?.ToString();
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity < 1)
            throw InvalidOrder();
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await AuthorizeAsync(tx, caller, ct);
        Guid operation = default;
        OperationReceipt? receipt = null;
        if (body != null)
        {
            if (!Guid.TryParse(body["operationId"]?.ToString(), out operation) || operation == Guid.Empty)
                throw InvalidOrder();
            receipt = new(caller, operation, "annual_seats", caller.CompanyUuid, body);
            if (await receipt.ReplayAsync(tx, ct) is { } previous) return previous;
            if (caller.Access.ReadOnly) throw new ProblemException(402, "subscription_read_only", "Pagamento necessário", "Assinatura em modo somente leitura.");
        }
        var today = BusinessDate.At(tx.Now);
        Guid cycle;
        DateOnly start, end;
        decimal price;
        await using (var cmd = tx.CreateCommand("""
            select id,starts_on,ends_on,unit_price from annual_seat_cycle
            where tenant_id=$1 and company_uuid=$2 and starts_on <= $3 and ends_on > $3 and deleted_at is null for share
            """))
        {
            OperationReceipt.Scope(cmd, caller);
            cmd.Parameters.AddWithValue(today);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.Conflict("annual_cycle_unavailable", "Nenhum ciclo anual ativo.");
            cycle = r.GetGuid(0);
            start = r.GetFieldValue<DateOnly>(1);
            end = r.GetFieldValue<DateOnly>(2);
            price = r.GetDecimal(3);
            if (await r.ReadAsync(ct)) throw ProblemException.Conflict("annual_cycle_unavailable", "Ciclos anuais sobrepostos.");
        }
        var days = end.DayNumber - start.DayNumber;
        var remaining = end.DayNumber - today.DayNumber;
        var total = decimal.Round(price * quantity * remaining / days, 2, MidpointRounding.AwayFromZero);
        if (total >= 10000000000m) throw InvalidOrder();
        var view = new JsonObject { ["quantity"] = quantity, ["annualUnitPrice"] = Money(price), ["total"] = Money(total),
            ["activationDate"] = Day(today), ["cycleStart"] = Day(start), ["renewalDate"] = Day(end),
            ["cycleDays"] = days, ["remainingDays"] = remaining };
        if (body == null) return Results.Text(view.ToJsonString(), "application/json");
        if (OperationReceipt.Number(body, "annualUnitPrice", 2) != price ||
            OperationReceipt.Number(body, "expectedTotal", 2) != total || body["activationDate"]?.ToString() != Day(today) ||
            body["renewalDate"]?.ToString() != Day(end))
            throw ProblemException.Conflict("seat_quote_changed", "Atualize a simulação antes de contratar.");
        Guid? invoice = null;
        if (total > 0)
        {
            invoice = Guid.CreateVersion7();
            await using var cmd = tx.CreateCommand("""
                insert into invoice(tenant_id,company_uuid,id,company_id,company_name,plan_id,period_start,period_end,
                    amount,discount,credit_applied,total,refunded,status,due_at,created_at,annual_seat,note)
                select s.tenant_id,s.company_uuid,$3,c.id,c.legal_name,s.plan_id,$4,$5,$6,0,0,$6,0,'open',$4,$4,true,'Vagas anuais'
                from subscription s join company c on (s.tenant_id,s.company_uuid)=(c.tenant_id,c.company_uuid)
                where s.tenant_id=$1 and s.company_uuid=$2 and c.deleted_at is null
                """);
            OperationReceipt.Scope(cmd, caller);
            cmd.Parameters.AddWithValue(invoice.Value);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(3));
            cmd.Parameters.AddWithValue(total);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw ProblemException.NotFound();
            await tx.AuditAsync("Invoice", invoice.Value, AuditRevType.Create, view.ToJsonString(), ct);
        }
        await using var save = tx.CreateCommand("""
            insert into seat_addon(tenant_id,company_uuid,id,cycle_id,invoice_id,quantity,created_at)
            values ($1,$2,$3,$4,$5,$6,$7)
            """);
        OperationReceipt.Scope(save, caller);
        save.Parameters.AddWithValue(operation);
        save.Parameters.AddWithValue(cycle);
        save.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Uuid, (object?)invoice ?? DBNull.Value);
        save.Parameters.AddWithValue(quantity);
        save.Parameters.AddWithValue(tx.Now);
        await save.ExecuteNonQueryAsync(ct);
        view["operationId"] = operation;
        view["invoiceId"] = invoice;
        await tx.AuditAsync("SeatAddon", operation, AuditRevType.Create, view.ToJsonString(), ct);
        return await receipt!.FinishAsync(tx, view, ct);
    }
}
