using Decisao.Core.Api.Infrastructure.Mail;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class MailOutboxTests(ApiFixture fixture)
{
    private sealed class LocalMailer : IMailer
    {
        public int Calls;
        public string Html = "";
        public async Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default, Guid? messageId = null)
        {
            if (Interlocked.Increment(ref Calls) == 1)
                throw new IOException("secret");
            Html = htmlBody;
            await Task.Delay(100, ct);
        }
    }

    [Fact]
    public async Task RetriesWithoutLeakingErrorsAndLocksMessagesAcrossWorkers()
    {
        var api = fixture.Api;
        var source = api.Services.GetRequiredService<NpgsqlDataSource>();
        await using var conn = await source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var lockOthers = new NpgsqlCommand("select id from email_outbox where status = 'pending' for update", conn, tx);
        await lockOthers.ExecuteNonQueryAsync();
        var id = Guid.CreateVersion7();
        await api.Exec("""
            insert into email_outbox(id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, 'test@example.test', 'welcome', '{"company":"Loja <B>"}', 'pending', 0, now(), now())
            """, id);
        var mailer = new LocalMailer();
        var job = new MailOutbox(source, mailer, NullLogger<MailOutbox>.Instance);
        Assert.True(await job.DispatchNextAsync(default));
        Assert.True(await api.Scalar<bool>("""
            select status = 'pending' and attempts = 1 and last_error = 'IOException' and send_after > now()
            from email_outbox where id = $1
            """, id));
        Assert.False(await job.DispatchNextAsync(default));
        await api.Exec("update email_outbox set send_after = now() where id = $1", id);
        var results = await Task.WhenAll(job.DispatchNextAsync(default), job.DispatchNextAsync(default));
        Assert.Single(results, sent => sent);
        Assert.Equal(2, mailer.Calls);
        Assert.Contains("Loja &lt;B&gt;", mailer.Html);
        Assert.True(await api.Scalar<bool>("""
            select status = 'sent' and attempts = 2 and sent_at is not null and last_error is null
            from email_outbox where id = $1
            """, id));
    }
}
