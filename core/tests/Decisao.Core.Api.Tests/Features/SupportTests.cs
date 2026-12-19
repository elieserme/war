using System.Net.Http.Headers;
using System.Text;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>
/// The support tickets (04 §15): a user opens one and the support answers it in the admin; the
/// operator opens one for a user, answers and closes it; a reply of the company reopens a ticket
/// closed for up to 7 days
/// </summary>
[Collection("api")]
public sealed class SupportTests(ApiFixture fixture)
{
    private const string SupportEmail = "suporte@e2e.test";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private TestApi Api => fixture.Api;

    /// <summary>A multipart form with the text fields (name, value, ...) and the files in "files"</summary>
    private static MultipartFormDataContent Form(string[] fields, params (string Name, string Type, byte[] Data)[] files)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i + 1 < fields.Length; i += 2)
        {
            form.Add(new StringContent(fields[i + 1]), fields[i]);
        }
        foreach (var (name, type, data) in files)
        {
            var part = new ByteArrayContent(data);
            part.Headers.ContentType = new MediaTypeHeaderValue(type);
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"files\"", FileName = $"\"{name}\"" };
            form.Add(part);
        }
        return form;
    }

    /// <summary>How many e-mails of the template went to the address about the ticket</summary>
    private Task<long> Mailed(string address, string template, string number) => Api.Scalar<long>(
        "select count(*) from email_outbox where to_email = $1 and template = $2 and payload->>'number' = $3",
        address.ToLowerInvariant(), template, number);

    private static object Ticket(string subject = "Dúvida", string category = "question", string body = "Como emito um orçamento?") =>
        new { subject, category, body };

    [Fact]
    public async Task AUserOpensATicketAndTheSupportAnswersIt()
    {
        var owner = await Api.SignUp("Loja Suporte");
        var seller = await Api.Member(owner, "seller");
        var other = await Api.Member(owner, "seller");
        var admin = await Api.Member(owner, "admin");

        var opened = (await Api.Post("/v1/support/tickets", Form(
            ["subject", "Erro ao salvar o orçamento", "category", "problem", "body", "Aparece um erro.\nJá tentei duas vezes."],
            ("tela 1.png", "image/png", Uploads.Png()), (@"C:\docs\nota.pdf", "application/pdf", Pdf)), seller)).Expect(201);
        var id = opened.S("id");
        var number = opened.S("number");
        Assert.Equal("waiting_support", opened.S("status"));
        Assert.Equal("user", opened.S("openedBy"));
        Assert.Equal(seller.Email, opened.S("user.email"), ignoreCase: true);
        Assert.Equal("Aparece um erro.\nJá tentei duas vezes.", opened.S("messages.0.body"));
        Assert.Equal("user", opened.S("messages.0.author"));
        Assert.NotEqual("", opened.S("messages.0.authorName"));
        var files = opened["messages"]![0]!["attachments"]!.AsArray();
        Assert.Equal(2, files.Count);
        Assert.Equal("tela 1.png", files[0].S("fileName"));
        Assert.Equal("image/png", files[0].S("contentType"));
        Assert.Equal("nota.pdf", files[1].S("fileName"));
        Assert.Equal("application/pdf", files[1].S("contentType"));
        Assert.Equal(Pdf.Length.ToString(), files[1].S("size"));
        Assert.Contains($"{owner.CompanyId}/support/{id}/", files[1].S("url"));
        Assert.Equal(1L, await Mailed(SupportEmail, "support_opened", number));

        // Who sees it: the user, and support.manage (the owner and the admin); not another seller
        Assert.Single((await Api.Get("/v1/support/tickets", seller)).Expect(200).AsArray());
        Assert.Empty((await Api.Get("/v1/support/tickets", other)).Expect(200).AsArray());
        (await Api.Get($"/v1/support/tickets/{id}", other)).Problem(404, "not_found");
        (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "Eu também" }, other)).Problem(404, "not_found");
        var listed = await Api.Get("/v1/support/tickets?status=open", admin);
        Assert.Single(listed.Expect(200).AsArray());
        Assert.Equal("1", listed.Header("X-Total-Count"));
        Assert.Empty((await Api.Get("/v1/support/tickets?status=closed", admin)).Expect(200).AsArray());
        Assert.Empty((await Api.Get("/v1/support/tickets?mine=true", admin)).Expect(200).AsArray());
        Assert.Single((await Api.Get($"/v1/support/tickets?q={number}", owner)).Expect(200).AsArray());
        Assert.Single((await Api.Get("/v1/support/tickets?q=or%C3%A7amento", owner)).Expect(200).AsArray());
        Assert.Empty((await Api.Get("/v1/support/tickets?q=100%25", owner)).Expect(200).AsArray());
        Assert.Equal("Erro ao salvar o orçamento", (await Api.Get($"/v1/support/tickets/{id}", owner)).Expect(200).S("subject"));
        // Not from another company
        var stranger = await Api.SignUp("Outra Loja");
        (await Api.Get($"/v1/support/tickets/{id}", stranger)).Problem(404, "not_found");
        (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "Oi" }, stranger)).Problem(404, "not_found");

        // The support answers: the ticket waits for the user, who hears of it
        var (op, _, _, _) = await Api.Operator();
        (await Api.Get("/v1/platform/support/tickets", owner)).Problem(401, "token_invalid");
        var found = (await Api.Get($"/v1/platform/support/tickets?status=waiting_support&q={number}", op)).Expect(200).AsArray();
        Assert.Single(found);
        Assert.Equal("Loja Suporte", found[0].S("companyName"));
        var answered = (await Api.Post($"/v1/platform/support/tickets/{id}/messages", new { body = "Corrigimos; pode tentar de novo?" }, op))
            .Expect(201);
        Assert.Equal("waiting_user", answered.S("status"));
        Assert.Equal("operator", answered.S("lastAuthor"));
        Assert.Equal("operator", answered.S("messages.1.author"));
        Assert.Equal("2", answered.S("messageCount"));
        Assert.Equal(1L, await Mailed(seller.Email, "support_reply", number));

        // The user answers back
        var again = (await Api.Post($"/v1/support/tickets/{id}/messages",
            Form(["body", "Funcionou, obrigado!"], ("ok.png", "image/png", Uploads.Png())), seller)).Expect(201);
        Assert.Equal("waiting_support", again.S("status"));
        Assert.Single(again["messages"]![2]!["attachments"]!.AsArray());
        Assert.Equal(1L, await Mailed(SupportEmail, "support_user_reply", number));

        // Closed: the user hears of it, and may reopen it by replying within 7 days
        var closed = (await Api.Post($"/v1/platform/support/tickets/{id}/close", null, op)).Expect(200);
        Assert.Equal("closed", closed.S("status"));
        Assert.NotNull(closed["reopenUntil"]);
        Assert.Equal(1L, await Mailed(seller.Email, "support_closed", number));
        (await Api.Post($"/v1/platform/support/tickets/{id}/close", null, op)).Problem(409, "ticket_closed");
        var reopened = (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "Voltou a acontecer." }, seller)).Expect(201);
        Assert.Equal("waiting_support", reopened.S("status"));
        Assert.Null(reopened["closedAt"]);
        // After 7 days, a reply is a new ticket
        (await Api.Post($"/v1/platform/support/tickets/{id}/close", null, op)).Expect(200);
        await Api.Exec("update support_ticket set closed_at = now() - interval '8 days' where id = $1", Guid.Parse(id));
        (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "E agora?" }, seller)).Problem(409, "ticket_closed");
        // The support may always reopen it
        Assert.Equal("waiting_user",
            (await Api.Post($"/v1/platform/support/tickets/{id}/messages", new { body = "Reabrimos." }, op)).Expect(201).S("status"));

        // The close refused (409) audits nothing
        Assert.Equal(4L, await Api.Scalar<long>(
            "select count(*) from platform_audit where target_type = 'support_ticket' and target_id = $1", id));
        Assert.Equal(2L, await Api.Scalar<long>(
            "select count(*) from platform_audit where action = 'support.ticket_closed' and target_id = $1", id));
    }

    [Fact]
    public async Task AnOperatorOpensATicketForAUser()
    {
        var owner = await Api.SignUp("Loja Contato");
        var stranger = await Api.SignUp("Loja Alheia");
        var (op, _, _, _) = await Api.Operator();
        object Body(string? company = null, string? user = null, bool noUser = false) => new
        {
            companyId = company ?? owner.CompanyId.ToLowerInvariant(), userId = noUser ? null : user ?? owner.Auth.S("user.id"),
            subject = "Confirme o endereço", category = "question", body = "Precisamos confirmar o endereço da empresa.",
        };
        var opened = (await Api.Post("/v1/platform/support/tickets", Body(), op)).Expect(201);
        var id = opened.S("id");
        Assert.Equal("waiting_user", opened.S("status"));
        Assert.Equal("operator", opened.S("openedBy"));
        Assert.Equal(owner.CompanyId, opened.S("companyId"));
        Assert.Equal(1L, await Mailed(owner.Email, "support_created", opened.S("number")));
        Assert.Equal("operator", (await Api.Get($"/v1/support/tickets/{id}", owner)).Expect(200).S("messages.0.author"));
        Assert.Single((await Api.Get($"/v1/platform/support/tickets?companyId={owner.CompanyId}", op)).Expect(200).AsArray());
        Assert.Empty((await Api.Get($"/v1/platform/support/tickets?companyId={owner.CompanyId}&category=billing", op)).Expect(200).AsArray());
        Assert.Equal(1L, await Api.Scalar<long>(
            "select count(*) from platform_audit where action = 'support.ticket_opened' and target_id = $1", id));
        // The user answers: the support hears of it
        (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "Está certo." }, owner)).Expect(201);
        Assert.Equal(1L, await Mailed(SupportEmail, "support_user_reply", opened.S("number")));

        // The user must be of the company
        (await Api.Post("/v1/platform/support/tickets", Body(user: stranger.Auth.S("user.id")), op)).Invalid("userId");
        (await Api.Post("/v1/platform/support/tickets", Body(company: Values.Cnpj()), op)).Invalid("companyId");
        (await Api.Post("/v1/platform/support/tickets", Body(noUser: true), op)).Invalid("userId");
        // Only operators
        (await Api.Post("/v1/platform/support/tickets", Body(), owner)).Problem(401, "token_invalid");
        (await Api.Get($"/v1/platform/support/tickets/{Values.UuidV7()}", op)).Problem(404, "not_found");
        (await Api.Post($"/v1/platform/support/tickets/{Values.UuidV7()}/close", null, op)).Problem(404, "not_found");
    }

    [Fact]
    public async Task ATicketIsChecked()
    {
        var owner = await Api.SignUp("Loja Regras");
        (await Api.Post("/v1/support/tickets", Ticket(subject: " "), owner)).Invalid("subject");
        (await Api.Post("/v1/support/tickets", Ticket(subject: new string('a', 201)), owner)).Invalid("subject");
        (await Api.Post("/v1/support/tickets", Ticket(category: "urgent"), owner)).Invalid("category");
        (await Api.Post("/v1/support/tickets", Ticket(body: ""), owner)).Invalid("body");
        (await Api.Post("/v1/support/tickets", null, owner)).Invalid("request");
        (await Api.Post("/v1/support/tickets", new RawJson("{\"subject\": 1}"), owner)).Problem(400, "bad_request");
        string[] fields = ["subject", "S", "category", "problem", "body", "B"];
        var six = Enumerable.Range(0, 6).Select(i => ($"{i}.png", "image/png", Uploads.Png())).ToArray();
        (await Api.Post("/v1/support/tickets", Form(fields, six), owner)).Invalid("files");
        (await Api.Post("/v1/support/tickets", Form(fields, ("script.sh", "image/png", "#!/bin/sh\necho oi\n"u8.ToArray())), owner))
            .Problem(415, "unsupported_media_type");
        (await Api.Post("/v1/support/tickets", Form(fields, ("vazio.pdf", "application/pdf", [])), owner)).Invalid("files[0]");
        // 10 MB in all, under the limit of the body
        var half = "%PDF-1.4\n"u8.ToArray().Concat(new byte[5_300_000]).ToArray();
        (await Api.Post("/v1/support/tickets", Form(fields, ("a.pdf", "application/pdf", half), ("b.pdf", "application/pdf", half)), owner))
            .Invalid("files");
        Assert.Equal(0L, await Api.Scalar<long>("select count(*) from support_ticket where company_id = $1", owner.CompanyId));

        // A read-only company (unpaid) may still ask for help
        await Api.Exec("update subscription set status = 'read_only' where company_id = $1", owner.CompanyId);
        Api.Invalidate();
        (await Api.Post("/v1/colors", new { name = "Verde" }, owner)).Problem(402, "subscription_read_only");
        var id = (await Api.Post("/v1/support/tickets", Ticket(category: "billing"), owner)).Expect(201).S("id");
        (await Api.Post($"/v1/support/tickets/{id}/messages", new { body = "Já paguei." }, owner)).Expect(201);

        // A suspended member opens none
        await Api.Exec("update subscription set status = 'active' where company_id = $1", owner.CompanyId);
        Api.Invalidate();
        var seller = await Api.Member(owner, "seller");
        (await Api.Put($"/v1/users/{await Api.MemberId(owner, seller.Email)}",
            new { roleIds = new[] { await Api.RoleId(owner, "seller") }, status = "suspended" }, owner)).Expect(200);
        (await Api.Post("/v1/support/tickets", Ticket(), seller)).Problem(403, "membership_inactive");
    }
}
