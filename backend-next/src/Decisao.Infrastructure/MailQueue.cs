using Npgsql;

namespace Decisao.Infrastructure;

public sealed record MailMessageData(string Recipient, string Template, string? Token)
{
    public const string Purpose = "decisao.mail.v1";
}

// A worker owns one job for the duration of a bounded send. Delivery is at least once.
public sealed class MailQueue(NpgsqlDataSource source)
{
    public async Task<bool> Dispatch(Func<string, CancellationToken, Task> send, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, payload FROM identity.mail_outbox
            WHERE sent_at IS NULL AND attempts < 6 AND next_attempt <= now()
            ORDER BY next_attempt LIMIT 1 FOR UPDATE SKIP LOCKED
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return false;
        var id = reader.GetGuid(0);
        var payload = reader.GetString(1);
        await reader.CloseAsync();
        Exception? failure = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await send(payload, timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { failure = ex; }
        cmd.CommandText = failure is null
            ? "UPDATE identity.mail_outbox SET sent_at = now(), payload = '' WHERE id = @id"
            : """
              UPDATE identity.mail_outbox SET attempts = attempts + 1,
                  next_attempt = now() + interval '15 seconds' * power(2, attempts)
              WHERE id = @id
              """;
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        if (failure is not null) throw new InvalidOperationException($"Mail delivery failed for job {id}.");
        return true;
    }
}
