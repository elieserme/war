using Decisao.Api.Common.Mail;
using Decisao.Api.Infrastructure.Jobs;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Decisao.Api.Tests.Features;

/// <summary>The e-mail outbox and the hourly cleanup of expired tokens and invitations (02 §12)</summary>
[Collection("api")]
public sealed class MailTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<T> InScope<T>(Func<AppDbContext, Task<T>> job)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await job(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>The cleanup, waiting while another test holds its lock</summary>
    private async Task Cleaned()
    {
        while (!await InScope(db => Cleanup.Run(db)))
        {
            await Task.Delay(50);
        }
    }

    /// <summary>Moves the expiry of the invitation to the e-mail back by the time, accepted when said</summary>
    private Task Expire(string address, TimeSpan ago, bool accepted = false) =>
        Api.Exec("update invitation set expires_at = $1" + (accepted ? ", status = 'accepted'" : "") + " where email = $2",
            DateTime.UtcNow - ago, address.ToLowerInvariant());

    private async Task<string> InvitationStatus(string address) =>
        await Api.Scalar<string>("select status from invitation where email = $1", address.ToLowerInvariant()) ?? "";

    [Fact]
    public void TheTemplatesAreInPortuguese()
    {
        var message = MailTemplates.Render("invite", "a@b.c", new Dictionary<string, string>
        {
            ["name"] = "Ana", ["company"] = "Loja <A>", ["hours"] = "72", ["link"] = "https://x/?token=1&a=2",
        });
        Assert.Equal("Convite para Loja <A>", message.Subject);
        Assert.Contains("Olá, Ana,", message.Text);
        Assert.Contains("Loja &lt;A&gt;. O convite vale por 72 horas.", message.Html);
        Assert.Contains("href=\"https://x/?token=1&amp;a=2\"", message.Html);
        Assert.Throws<InvalidOperationException>(() => MailTemplates.Render("nope", "a@b.c", new Dictionary<string, string>()));
    }

    /// <summary>The payloads of every template, as the API enqueues them</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> Samples = new()
    {
        ["welcome"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["link"] = "https://app.decisao.net/" },
        ["invite"] = new() { ["name"] = "", ["company"] = "Loja A", ["hours"] = "72", ["link"] = "https://app.decisao.net/auth/invite?token=x" },
        ["reset_password"] = new() { ["name"] = "Ana", ["minutes"] = "30", ["link"] = "https://app.decisao.net/auth/change-password?token=x" },
        ["company_inactive"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["days"] = "14", ["inactiveDays"] = "76", ["deleteOn"] = "03/12/2026", ["link"] = "https://app.decisao.net/" },
        ["invoice_created"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "2026-000123", ["total"] = "R$ 89,90", ["plan"] = "Essencial", ["period"] = "dezembro de 2026", ["dueOn"] = "10/12/2026", ["link"] = "https://app.decisao.net/settings/subscription" },
        ["invoice_due_soon"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "2026-000123", ["total"] = "R$ 89,90", ["dueOn"] = "10/12/2026", ["link"] = "https://app.decisao.net/settings/subscription" },
        ["invoice_overdue"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "2026-000123", ["total"] = "R$ 89,90", ["dueOn"] = "10/12/2026", ["readOnlyOn"] = "17/12/2026", ["link"] = "https://app.decisao.net/settings/subscription" },
        ["subscription_read_only"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "2026-000123", ["total"] = "R$ 89,90", ["link"] = "https://app.decisao.net/settings/subscription" },
        ["invoice_paid"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "2026-000123", ["total"] = "R$ 89,90", ["link"] = "https://app.decisao.net/settings/subscription" },
        ["support_opened"] = new() { ["company"] = "Loja A", ["number"] = "42", ["subject"] = "Erro ao emitir o orçamento", ["category"] = "Problema", ["author"] = "Ana", ["excerpt"] = "Ao salvar o orçamento aparece um erro.\nJá tentei duas vezes.", ["link"] = "https://admin.decisao.net/support/x" },
        ["support_user_reply"] = new() { ["company"] = "Loja A", ["number"] = "42", ["subject"] = "Erro ao emitir o orçamento", ["author"] = "Ana", ["excerpt"] = "Segue o print.", ["link"] = "https://admin.decisao.net/support/x" },
        ["support_reply"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "42", ["subject"] = "Erro ao emitir o orçamento", ["excerpt"] = "Corrigimos o problema; pode tentar de novo?", ["link"] = "https://app.decisao.net/support/x" },
        ["support_created"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "43", ["subject"] = "Atualização do cadastro", ["excerpt"] = "Precisamos confirmar o endereço da empresa.", ["link"] = "https://app.decisao.net/support/y" },
        ["support_closed"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["number"] = "42", ["subject"] = "Erro ao emitir o orçamento", ["link"] = "https://app.decisao.net/support/x" },
        ["certificate_expiring"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["days"] = "7", ["validUntil"] = "29/11/2026", ["link"] = "https://app.decisao.net/settings/fiscal" },
        ["certificate_expired"] = new() { ["name"] = "Ana", ["company"] = "Loja A", ["days"] = "0", ["validUntil"] = "22/11/2026", ["link"] = "https://app.decisao.net/settings/fiscal" },
        ["mfa_enabled"] = new() { ["name"] = "Ana", ["link"] = "https://app.decisao.net/account/security" },
        ["mfa_disabled"] = new() { ["name"] = "Ana", ["by"] = "Bruno, proprietário de Loja A", ["link"] = "https://app.decisao.net/account/security" },
        ["mfa_recovery_used"] = new() { ["name"] = "Ana", ["left"] = "9", ["link"] = "https://app.decisao.net/account/security" },
    };

    /// <summary>MAIL_PREVIEW_DIR=dir writes the pages, to look at them in a browser</summary>
    [Fact]
    public void EveryEmailHasItsHTMLAndText()
    {
        var preview = Environment.GetEnvironmentVariable("MAIL_PREVIEW_DIR");
        foreach (var (name, payload) in Samples)
        {
            var m = MailTemplates.Render(name, "ana@e2e.test", payload);
            foreach (var want in new[] { "<!DOCTYPE html>", "decisao.net", payload["link"], ">" + m.Subject + "<" })
            {
                Assert.True(m.Html.Contains(want), $"{name}: the HTML has no {want}");
            }
            Assert.True(m.Text.Contains(payload["link"]) && !m.Text.Contains('<'), $"{name}: the text: {m.Text}");
            if (name.StartsWith("invoice", StringComparison.Ordinal))
            {
                Assert.Contains("R$ 89,90", m.Html);
            }
            if (!string.IsNullOrEmpty(preview))
            {
                File.WriteAllText(Path.Combine(preview, name + ".html"), m.Html);
                File.WriteAllText(Path.Combine(preview, name + ".txt"), m.Subject + "\n\n" + m.Text);
            }
        }
    }

    [Fact]
    public void TheEmailEscapesThePayload()
    {
        var m = MailTemplates.Render("welcome", "x@e2e.test", new Dictionary<string, string>
        {
            ["name"] = "<b>Ana</b>", ["company"] = "\"Loja\" & <i>", ["link"] = "javascript:alert(1)",
        });
        Assert.DoesNotContain("<b>Ana", m.Html);
        Assert.DoesNotContain("<i>", m.Html);
        Assert.DoesNotContain("href=\"javascript:", m.Html);
        Assert.Contains("&lt;b&gt;Ana&lt;/b&gt;", m.Html);
    }

    [Fact]
    public void AnEmailWithoutAValueLeavesItsRowOut()
    {
        var m = MailTemplates.Render("invoice_created", "x@e2e.test", new Dictionary<string, string>
        {
            ["company"] = "Loja A", ["number"] = "1", ["total"] = "R$ 1,00",
        });
        Assert.DoesNotContain(">Plano<", m.Html);
        Assert.DoesNotContain(">Vencimento<", m.Html);
        Assert.Contains(">Valor<", m.Html);
    }

    [Fact]
    public async Task TheOutboxIsSentAndFailuresAreRetried()
    {
        var owner = await Api.SignUp("Loja A");
        var mailer = new MockMailer(NullLogger<MockMailer>.Instance);
        // Other tests share the outbox: send until this one is out
        async Task SendAll()
        {
            while (await InScope(db => MailSender.SendPending(db, mailer, NullLogger.Instance)) > 0)
            {
            }
        }
        await SendAll();
        Assert.Equal("sent", await Api.Scalar<string>("select status from email_outbox where to_email = $1 and template = 'welcome'", owner.Email));
        Assert.Contains("Loja A", mailer.Sent.Last(m => m.To == owner.Email).Html);
        // An unknown template fails, and waits a minute for the next attempt
        await Api.Exec("""
            insert into email_outbox (id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, $2, 'nope', '{}', 'pending', 0, now(), now())
            """, Guid.CreateVersion7(), owner.Email);
        await SendAll();
        Assert.Equal((short)1, await Api.Scalar<short>("select attempts from email_outbox where to_email = $1 and template = 'nope'", owner.Email));
        Assert.True(await Api.Scalar<bool>("select send_after > now() from email_outbox where to_email = $1 and template = 'nope'", owner.Email));
        Assert.Contains("unknown e-mail template",
            await Api.Scalar<string>("select last_error from email_outbox where to_email = $1 and template = 'nope'", owner.Email));
    }

    [Fact]
    public async Task CleanupExpiresAndThenDeletesInvitations()
    {
        var owner = await Api.SignUp("Loja A");
        string fresh = Values.Email("recente"), expiring = Values.Email("vencendo"), old = Values.Email("antigo"), accepted = Values.Email("aceito");
        foreach (var address in new[] { fresh, expiring, old, accepted })
        {
            await Api.Invite(owner, address, "seller");
        }
        await Expire(expiring, TimeSpan.FromHours(1));
        await Expire(old, TimeSpan.FromDays(8));
        await Expire(accepted, TimeSpan.FromDays(30), accepted: true);
        await Cleaned();
        Assert.Equal("pending", await InvitationStatus(fresh));
        Assert.Equal("expired", await InvitationStatus(expiring));
        // Expired more than 7 days ago: the first run marks it, so it is deleted too
        Assert.Equal("", await InvitationStatus(old));
        Assert.Equal("accepted", await InvitationStatus(accepted));
    }

    [Fact]
    public async Task CleanupDeletesTokensExpiredForAWeek()
    {
        var owner = await Api.SignUp("Loja A");
        await Api.SignIn(owner.Email);
        var user = Guid.Parse(owner.Auth.S("user.id"));
        // All but the newest token expired 8 days ago
        await Api.Exec("""
            update refresh_token set expires_at = now() - interval '8 days'
            where user_id = $1 and id <> (select id from refresh_token where user_id = $1 order by created_at desc limit 1)
            """, user);
        await Cleaned();
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from refresh_token where user_id = $1", user));
    }

    /// <summary>With JOBS_ENABLED the worker sends the outbox by itself</summary>
    [Fact]
    public async Task TheWorkerSendsTheOutbox()
    {
        await using var api = await fixture.Start("JOBS_ENABLED", "true");
        var owner = await api.SignUp("Loja A");
        var status = "";
        for (var i = 0; i < 100 && status != "sent"; i++)
        {
            await Task.Delay(200);
            status = await api.Scalar<string>("select status from email_outbox where to_email = $1 and template = 'welcome'", owner.Email) ?? "";
        }
        Assert.Equal("sent", status);
        var mailer = (MockMailer)api.Services.GetRequiredService<IMailer>();
        Assert.Contains(mailer.Sent, m => m.To == owner.Email && m.Subject == "Bem-vindo à Loja A");
    }

    /// <summary>With several replicas, a run is skipped while another one holds the job's lock</summary>
    [Fact]
    public async Task CleanupSkipsWhileAnotherReplicaRunsIt()
    {
        var owner = await Api.SignUp("Loja A");
        var expiring = Values.Email("vencendo");
        await Api.Invite(owner, expiring, "seller");
        // Locked before it expires, so the cleanups of the other tests cannot expire it either
        await using var other = new NpgsqlConnection(Api.AdminUrl);
        await other.OpenAsync();
        await using (var tx = await other.BeginTransactionAsync())
        {
            await using (var lockCommand = new NpgsqlCommand($"select pg_advisory_xact_lock({Cleanup.CleanupLock})", other, tx))
            {
                await lockCommand.ExecuteNonQueryAsync();
            }
            await Expire(expiring, TimeSpan.FromHours(1));
            Assert.False(await InScope(db => Cleanup.Run(db)));
            Assert.Equal("pending", await InvitationStatus(expiring));
            await tx.RollbackAsync();
        }
        await Cleaned();
        Assert.Equal("expired", await InvitationStatus(expiring));
    }
}

/// <summary>The SMTP mailer against a real server (Mailpit)</summary>
public sealed class SmtpMailerTests
{
    [Fact]
    public async Task AnEmailGoesOutBySmtp()
    {
        await using var mailpit = new DotNet.Testcontainers.Builders.ContainerBuilder("axllent/mailpit:v1.27")
            .WithPortBinding(1025, true).WithPortBinding(8025, true)
            .WithWaitStrategy(DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/readyz").ForPort(8025)))
            .Build();
        await mailpit.StartAsync();
        var settings = new Decisao.Api.Common.Settings.AppSettings
        {
            MailFrom = "decisao.net <nao-responda@decisao.net>", SmtpHost = mailpit.Hostname, SmtpPort = mailpit.GetMappedPublicPort(1025),
        };
        var message = MailTemplates.Render("reset_password", "ana@e2e.test",
            new Dictionary<string, string> { ["name"] = "Ana", ["minutes"] = "30", ["link"] = "https://x/reset?token=1" });
        await new SmtpMailer(settings).Send(message, CancellationToken.None);
        using var http = new HttpClient { BaseAddress = new Uri($"http://{mailpit.Hostname}:{mailpit.GetMappedPublicPort(8025)}") };
        var list = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync("/api/v1/messages"))!;
        var sent = list["messages"]![0]!;
        Assert.Equal("Redefinição de senha", (string?)sent["Subject"]);
        Assert.Equal("ana@e2e.test", (string?)sent["To"]![0]!["Address"]);
        Assert.Equal("nao-responda@decisao.net", (string?)sent["From"]!["Address"]);
        var full = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync($"/api/v1/message/{(string?)sent["ID"]}"))!;
        Assert.Contains("O link vale por 30 minutos", (string?)full["Text"]);
        Assert.Contains("<a href=\"https://x/reset?token=1\" target=\"_blank\"", (string?)full["HTML"]);
        Assert.Contains(">Redefinir a senha</a>", (string?)full["HTML"]);
    }
}
