using Decisao.Api.Infrastructure.Jobs;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Features;

/// <summary>
/// A visitor sends the contact form of the website; an operator sees it in the admin, replies by
/// e-mail, closes and reopens it; the cleanup applies the retention of the privacy policy
/// </summary>
[Collection("api")]
public sealed class ContactTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task Cleaned()
    {
        while (true)
        {
            await using var scope = Api.Services.CreateAsyncScope();
            if (await Cleanup.Run(scope.ServiceProvider.GetRequiredService<AppDbContext>()))
            {
                return;
            }
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task TheContactFormLifecycle()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja Contato");

        // The checks of the public route
        (await Api.Post("/v1/contact", new { })).Invalid("name", "email", "subject", "message");
        (await Api.Post("/v1/contact", null)).Invalid("request");
        (await Api.Post("/v1/contact", new { name = "Visitante", email = "invalido", subject = "Assunto", message = "Oi", locale = "fr" }))
            .Invalid("email", "locale");
        (await Api.Post("/v1/contact", new { name = "V", email = "v@e2e.test", subject = new string('a', 201), message = "Oi", phone = new string('1', 41) }))
            .Invalid("subject", "phone");

        // The honeypot: a bot that fills "website" gets a 201 and no record
        var bot = (await Api.Post("/v1/contact",
            new { name = "Bot", email = "bot@spam.test", subject = "Buy now", message = "Spam", website = "https://spam.example" })).Expect(201);
        Assert.Equal("0", bot.S("number"));
        Assert.Equal(0L, await Api.Scalar<long>("select count(*) from contact_message where email = 'bot@spam.test'"));

        var visitor = Values.Email("visitante");
        var created = (await Api.Post("/v1/contact", new
        {
            name = " Maria Silva ", email = visitor.ToUpperInvariant(), phone = "+55 11 99999-0000", subject = "Dúvida sobre planos",
            message = "Olá, gostaria de saber se atende assistência técnica.", locale = "pt-br",
        })).Expect(201);
        var id = created.S("id");
        Assert.True(long.Parse(created.S("number")) >= 1);
        // The support hears of it, with the link to the admin
        Assert.Contains(id, await Api.Scalar<string>(
            "select payload->>'link' from email_outbox where to_email = 'suporte@e2e.test' and template = 'contact_received' and payload->>'number' = $1",
            created.S("number")));

        // Only the operators
        (await Api.Get("/v1/platform/contacts")).Problem(401, "unauthorized");
        (await Api.Get("/v1/platform/contacts", owner)).Problem(401, "token_invalid");

        var list = (await Api.Get($"/v1/platform/contacts?status=active&q={Uri.EscapeDataString(visitor)}", op)).Expect(200).AsArray();
        Assert.Single(list);
        Assert.Equal("open", list[0].S("status"));
        Assert.Equal(visitor, list[0].S("email"));
        Assert.Single((await Api.Get($"/v1/platform/contacts?q={created.S("number")}&status=open", op)).Expect(200).AsArray());
        Assert.Empty((await Api.Get($"/v1/platform/contacts?status=replied&q={Uri.EscapeDataString(visitor)}", op)).Expect(200).AsArray());

        var detail = (await Api.Get($"/v1/platform/contacts/{id}", op)).Expect(200);
        Assert.Equal("Maria Silva", detail.S("name"));
        Assert.Equal("+55 11 99999-0000", detail.S("phone"));
        Assert.Equal("Dúvida sobre planos", detail.S("subject"));
        Assert.Equal("Olá, gostaria de saber se atende assistência técnica.", detail.S("message"));
        Assert.Empty(detail["replies"]!.AsArray());
        (await Api.Get($"/v1/platform/contacts/{Values.UuidV7()}", op)).Problem(404, "not_found");

        // The operator replies
        (await Api.Post($"/v1/platform/contacts/{id}/replies", new { body = "   " }, op)).Invalid("body");
        (await Api.Post($"/v1/platform/contacts/{Values.UuidV7()}/replies", new { body = "Oi" }, op)).Problem(404, "not_found");
        var replied = (await Api.Post($"/v1/platform/contacts/{id}/replies",
            new { body = "Olá Maria! Sim, o sistema possui módulo completo de ordens de serviço." }, op)).Expect(201);
        Assert.Equal("replied", replied.S("status"));
        Assert.Equal("1", replied.S("replyCount"));
        Assert.Single(replied["replies"]!.AsArray());
        Assert.Equal("Operadora", replied.S("replies.0.authorName"));
        Assert.NotNull(replied["repliedAt"]);
        // The visitor gets the reply
        Assert.Contains("módulo completo de ordens de serviço", await Api.Scalar<string>(
            "select payload->>'reply' from email_outbox where to_email = $1 and template = 'contact_reply'", visitor));
        Assert.Equal("suporte@e2e.test", await Api.Scalar<string>(
            "select payload->>'replyEmail' from email_outbox where to_email = $1 and template = 'contact_reply'", visitor));
        Assert.Equal("contact.replied",
            (await Api.Get($"/v1/platform/audit?targetType=contact_message&targetId={id}", op)).Expect(200).S("0.action"));

        // Closed, and a conflict the second time
        Assert.Equal("closed", (await Api.Post($"/v1/platform/contacts/{id}/close", null, op)).Expect(200).S("status"));
        (await Api.Post($"/v1/platform/contacts/{id}/close", null, op)).Problem(409, "contact_closed");
        Assert.Empty((await Api.Get($"/v1/platform/contacts?status=active&q={Uri.EscapeDataString(visitor)}", op)).Expect(200).AsArray());
        Assert.Single((await Api.Get($"/v1/platform/contacts?status=closed&q={Uri.EscapeDataString(visitor)}", op)).Expect(200).AsArray());

        // Reopened: replied, as it had a reply
        Assert.Equal("replied", (await Api.Post($"/v1/platform/contacts/{id}/reopen", null, op)).Expect(200).S("status"));
        (await Api.Post($"/v1/platform/contacts/{id}/reopen", null, op)).Problem(409, "contact_not_closed");

        // A reply to a closed one reopens it
        (await Api.Post($"/v1/platform/contacts/{id}/close", null, op)).Expect(200);
        var again = (await Api.Post($"/v1/platform/contacts/{id}/replies", new { body = "Mais um detalhe!" }, op)).Expect(201);
        Assert.Equal("replied", again.S("status"));
        Assert.Null(again["closedAt"]);
        Assert.Equal(2, again["replies"]!.AsArray().Count);
    }

    [Fact]
    public async Task TheCleanupAppliesTheContactRetention()
    {
        var (op, _, _, _) = await Api.Operator();
        async Task<(Guid Id, string Email)> Send(string name)
        {
            var address = Values.Email(name);
            var id = (await Api.Post("/v1/contact", new { name = "Visitante " + name, email = address, subject = "Assunto", message = "Mensagem de " + name }))
                .Expect(201).S("id");
            (await Api.Post($"/v1/platform/contacts/{id}/replies", new { body = "Resposta para " + name }, op)).Expect(201);
            (await Api.Post($"/v1/platform/contacts/{id}/close", null, op)).Expect(200);
            return (Guid.Parse(id), address);
        }
        var (old, oldEmail) = await Send("antigo");
        var (middle, _) = await Send("meio");
        var (fresh, freshEmail) = await Send("recente");
        await Api.Exec("update contact_message set ip = '203.0.113.7' where id = any($1)", new[] { old, middle, fresh });

        async Task Age(Guid id, int months)
        {
            await Api.Exec("""
                update contact_message set created_at = now() - make_interval(months => $2),
                    last_activity_at = now() - make_interval(months => $2), closed_at = now() - make_interval(months => $2)
                where id = $1
                """, id, months);
            await Api.Exec("""
                update email_outbox set created_at = now() - make_interval(months => $2)
                where template in ('contact_received', 'contact_reply')
                    and payload->>'number' = (select number::text from contact_message where id = $1)
                """, id, months);
        }
        await Age(old, 13);
        await Age(middle, 7);
        // The e-mails of the old message are no longer pending
        await Api.Exec("update email_outbox set status = 'sent' where to_email = $1 or payload->>'email' = $1", oldEmail);
        await Cleaned();

        Task<long> Count(string sql, params object[] args) => Api.Scalar<long>(sql, args);
        // 13 months: the message, its replies, its e-mails and the address in the audit are gone
        Assert.Equal(0L, await Count("select count(*) from contact_message where id = $1", old));
        Assert.Equal(0L, await Count("select count(*) from contact_reply where contact_id = $1", old));
        Assert.Equal(0L, await Count("select count(*) from email_outbox where to_email = $1 or payload->>'email' = $1", oldEmail));
        Assert.Equal(2L, await Count("select count(*) from platform_audit where target_id = $1", old.ToString()));
        Assert.Equal(0L, await Count("select count(*) from platform_audit where target_id = $1 and data ? 'email'", old.ToString()));
        // 7 months: kept, without the IP
        Assert.Equal(1L, await Count("select count(*) from contact_message where id = $1 and ip is null", middle));
        // Recent: kept whole
        Assert.Equal(1L, await Count("select count(*) from contact_message where id = $1 and ip is not null", fresh));
        Assert.Equal(1L, await Count("select count(*) from email_outbox where to_email = $1", freshEmail));
        Assert.Equal(2L, await Count("select count(*) from platform_audit where target_id = $1 and data ? 'email'", fresh.ToString()));
    }
}
