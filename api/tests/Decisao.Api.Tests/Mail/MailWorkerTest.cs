using Decisao.Api.Mail;
using Decisao.Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Api.Tests.Mail;

// The hourly cleanup of expired tokens and invitations (02 §12)
public sealed class MailWorkerTest(ApiFactory factory) : ApiTest(factory)
{
    private MailWorker Worker => Api.Services.GetRequiredService<MailWorker>();

    [Fact]
    public async Task CleanupExpiresAndThenDeletesInvitations()
    {
        var owner = await Api.Signup("Loja A");
        var fresh = Api.Email("recente");
        var expiring = Api.Email("vencendo");
        var old = Api.Email("antigo");
        var accepted = Api.Email("aceito");
        foreach (var email in new[] { fresh, expiring, old, accepted })
        {
            await Api.Invite(owner, email, "seller");
        }
        await Api.Database.Execute("update public.invitation set expires_at = now() - interval '1 hour' where email = $1", expiring);
        await Api.Database.Execute("update public.invitation set expires_at = now() - interval '8 days' where email = $1", old);
        await Api.Database.Execute("update public.invitation set status = 'accepted', expires_at = now() - interval '30 days' where email = $1", accepted);
        await Worker.Cleanup();
        Assert.Equal("pending", await Status(fresh));
        Assert.Equal("expired", await Status(expiring));
        // Expired more than 7 days ago: the first run marks it, so it is deleted too
        Assert.Null(await Status(old));
        Assert.Equal("accepted", await Status(accepted));
        await Worker.Cleanup();
        Assert.Equal("expired", await Status(expiring));
    }

    [Fact]
    public async Task CleanupDeletesTokensExpiredForAWeek()
    {
        var owner = await Api.Signup("Loja A");
        await Api.Signin(owner.Email, Api.Password);
        var user = Guid.Parse(owner.UserId);
        // The signup session expired 8 days ago, the signin session is current
        await Api.Database.Execute("update public.refresh_token set expires_at = now() - interval '8 days' where user_id = $1"
            + " and created_at < (select max(created_at) from public.refresh_token where user_id = $1)", user);
        await Worker.Cleanup();
        var rows = await Api.Database.Query("select count(*) from public.refresh_token where user_id = $1", user);
        Assert.Equal(1L, rows[0][0]);
    }

    // With several replicas, a run is skipped while another one holds the job's lock
    [Fact]
    public async Task CleanupSkipsWhileAnotherReplicaRunsIt()
    {
        var owner = await Api.Signup("Loja A");
        var expiring = Api.Email("vencendo");
        await Api.Invite(owner, expiring, "seller");
        await Api.Database.Execute("update public.invitation set expires_at = now() - interval '1 hour' where email = $1", expiring);
        await using (var other = new NpgsqlConnection(Api.Database.AdminUrl))
        {
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand("select pg_advisory_xact_lock($1)", other, transaction))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = MailWorker.CleanupLock });
                await command.ExecuteNonQueryAsync();
            }
            await Worker.Cleanup();
            Assert.Equal("pending", await Status(expiring));
            await transaction.RollbackAsync();
        }
        await Worker.Cleanup();
        Assert.Equal("expired", await Status(expiring));
    }

    private async Task<string?> Status(string email) =>
        (await Api.Database.Query("select status from public.invitation where email = $1", email.ToLowerInvariant())).FirstOrDefault()?[0] as string;
}
