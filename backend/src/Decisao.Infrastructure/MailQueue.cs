using Npgsql;

namespace Decisao.Infrastructure;

public sealed record MailMessageData(string Recipient, string Template, string? Token,FiscalMail? Invoice=null,FiscalNotice? Alert=null)
{
    public const string Purpose = "decisao.mail.v1";
}

public sealed record FiscalMail(string Key,string Xml,byte[] Pdf,DateTime RequestedAt)
{
    /// <summary>Checks whether the destination is usable for mail delivery.</summary>
    public static bool ValidAddress(string? value) => value is {Length:>0 and <=254} && !value.Any(char.IsControl) &&
        System.Net.Mail.MailAddress.TryCreate(value,out var address) && address.Address==value &&
        !value.Contains(',') && !value.Contains(';');

    /// <summary>Builds the outgoing message from the queued template and data.</summary>
    public System.Net.Mail.MailMessage Compose(string from,string recipient,string? allowed)
    {
        if (!ValidAddress(recipient) || recipient!=allowed || Key.Length!=50 || !Key.All(char.IsAsciiLetterOrDigit) ||
            !Pdf.AsSpan().StartsWith("%PDF-"u8) || string.IsNullOrWhiteSpace(Xml))
            throw new InvalidOperationException("Invalid restricted invoice delivery.");
        var message=new System.Net.Mail.MailMessage(from,recipient,"[HOMOLOGAÇÃO] NFS-e sem validade jurídica",
            FormattableString.Invariant($"Cópia de teste da NFS-e e do DANFSe em {RequestedAt:dd/MM/yyyy HH:mm} UTC.\nChave {Key}\nA situação pode ter mudado após a solicitação. Sem valor fiscal."));
        message.Attachments.Add(new System.Net.Mail.Attachment(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Xml)),
            "NFSe-"+Key+".xml","application/xml"));
        message.Attachments.Add(new System.Net.Mail.Attachment(new MemoryStream(Pdf),"DANFSe-"+Key+".pdf","application/pdf"));
        return message;
    }
}

public sealed class OutsideAlertWindow : Exception;
public sealed class SuppressedFiscalAlert : Exception;

// A worker owns one job for the duration of a bounded send. Delivery is at least once.
/// <summary>Coordinates pending mail delivery and retry state independently of the original HTTP transaction.</summary>
public sealed class MailQueue(NpgsqlDataSource source)
{
    private sealed record Claim(Guid Id, string Payload, DateTime Lease);

    // Commit the claim before contacting SMTP. A stopped worker leaves a recoverable job.
    private async Task<Claim?> ClaimNext(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            WITH candidate AS (
                SELECT id FROM identity.mail_outbox
                WHERE sent_at IS NULL AND attempts < 6 AND next_attempt <= now()
                ORDER BY next_attempt, id LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE identity.mail_outbox m SET next_attempt = now() + interval '1 minute'
            FROM candidate WHERE m.id = candidate.id
            RETURNING m.id, m.payload, m.next_attempt
            """);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new(reader.GetGuid(0), reader.GetString(1), reader.GetDateTime(2)) : null;
    }

    /// <summary>Delivers an eligible queued message and records success or retry state.</summary>
    public Task<bool> Dispatch(Func<string, CancellationToken, Task> send, CancellationToken ct) =>
        OperationMetrics.Poll("mail", () => Process(send, ct), ct);

    private async Task<OperationMetrics.QueueResult> Process(Func<string, CancellationToken, Task> send, CancellationToken ct)
    {
        var job = await ClaimNext(ct);
        if (job == null) return OperationMetrics.QueueResult.Idle;
        Exception? failure = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await send(job.Payload, timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { failure = ex; }

        // A later claim changes next_attempt, fencing off stale completions. Suppression is not delivery.
        const string owned = " WHERE id = @id AND sent_at IS NULL AND next_attempt = @lease";
        await using var cmd = source.CreateCommand(failure switch
        {
            null => "UPDATE identity.mail_outbox SET sent_at = now(), payload = ''" + owned,
            SuppressedFiscalAlert => "UPDATE identity.mail_outbox SET next_attempt = 'infinity', payload = ''" + owned,
            OutsideAlertWindow => "UPDATE identity.mail_outbox SET next_attempt = now() + interval '1 minute'" + owned,
            _ => """
                UPDATE identity.mail_outbox SET attempts = attempts + 1,
                    next_attempt = now() + interval '15 seconds' * power(2, attempts)
                """ + owned
        });
        cmd.Parameters.AddWithValue("id", job.Id);
        cmd.Parameters.AddWithValue("lease", job.Lease);
        if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new InvalidOperationException("Mail lease lost.");
        return failure switch
        {
            null => OperationMetrics.QueueResult.Processed,
            OutsideAlertWindow => OperationMetrics.QueueResult.Deferred,
            SuppressedFiscalAlert => OperationMetrics.QueueResult.Suppressed,
            _ => throw new InvalidOperationException($"Mail delivery failed for job {job.Id}.")
        };
    }
}
