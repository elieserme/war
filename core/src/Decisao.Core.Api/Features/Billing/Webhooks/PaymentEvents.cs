using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    // A delivery can be retried after a provider failure. Only a completed event can skip the lookup.
    private static Task<(Guid EventId, bool AlreadyProcessed)> ReceivePaymentEventAsync(
        DbSession db, string externalId, string topic, string dataId, string payloadJson, CancellationToken ct) =>
        db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            Guid? insertedId = null;
            {
                var insCmd = conn.Sql("""
                    insert into payment_event (id, provider, external_id, topic, resource_id, payload, received_at)
                    values ($1, 'mercadopago', $2, $3, $4, $5::jsonb, now())
                    on conflict (provider, external_id) do nothing
                    returning id
                    """, tx);
                var scalar = await insCmd.ExecuteScalarAsync([
                    Guid.CreateVersion7(),
                    externalId,
                    topic.Length > 50 ? topic[..50] : topic,
                    string.IsNullOrEmpty(dataId) ? (object)DBNull.Value : dataId,
                    PgSql.Typed(NpgsqlDbType.Jsonb, payloadJson)
                ], token);
                if (scalar is Guid g) insertedId = g;
            }

            if (insertedId.HasValue)
                return (insertedId.Value, false);

            var findCmd = conn.Sql("""
                select id, processed_at
                from payment_event
                where provider = 'mercadopago' and external_id = $1
                """, tx);
            await using var r = await findCmd.ExecuteReaderAsync([externalId], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.Internal();
            return (r.GetGuid(0), !r.IsDBNull(1));
        }, ct);

    private static async Task SavePaymentEventResultAsync(DbSession db, Guid eventId, DateTimeOffset? processedAt, string? error)
    {
        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            // A slower failed delivery must never reopen an event completed by a concurrent delivery.
            var cmd = conn.Sql("""
                update payment_event
                set processed_at = $1, error = $2
                where id = $3 and processed_at is null
                """, tx);
            await cmd.ExecuteAsync([
                processedAt.HasValue ? (object)processedAt.Value : DBNull.Value,
                error,
                eventId
            ], token);
            return true;
        }, CancellationToken.None);
    }
}
