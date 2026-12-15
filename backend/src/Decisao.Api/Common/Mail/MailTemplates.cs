using System.Text;

namespace Decisao.Api.Common.Mail;

/// <summary>An e-mail ready to send: in Portuguese, as text and HTML</summary>
public sealed record MailMessage(string To, string Subject, string Text, string Html);

/// <summary>
/// The e-mails of email_outbox.template (03 §11), of the decisao.net brand: a designed card (the
/// brand over it, a label and a heading, a callout in the color of the tone, the details as rows,
/// a button that also works in Outlook, the link to copy and a preheader), in tables and inline
/// styles, without images; the payload escaped and only web links in the button. The text version
/// carries the same content. The same e-mails as the Go API (api/internal/core/mail.go, mail.html).
/// </summary>
public static class MailTemplates
{
    private const string Brand = "decisao.net";
    private const string BrandUrl = "https://decisao.net";
    private const string Navy = "#223170";
    private const string Font = "font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;";

    /// <summary>The colors of a tone: the label, the callout and its border</summary>
    private sealed record Tone(string Fg, string Bg, string Border);

    private static readonly Dictionary<string, Tone> Tones = new()
    {
        ["info"] = new(Navy, "#eef1fb", Navy),
        ["warning"] = new("#8a5300", "#fff6e5", "#f0b44c"),
        ["danger"] = new("#a1261d", "#fdeeec", "#e8837a"),
        ["success"] = new("#1d6b3f", "#e9f7ef", "#5fbf86"),
    };

    /// <summary>
    /// The content of an e-mail: a heading over the greeting, paragraphs, an optional callout in
    /// the color of the tone, rows of details (those without a value are left out), the button
    /// and a note
    /// </summary>
    private sealed record Content(string Subject, string Eyebrow, string Tone, string Heading, string[] Paragraphs)
    {
        public string Callout { get; init; } = "";
        public (string Label, string Value)[] Details { get; init; } = [];
        public string Action { get; init; } = "";
        public string Note { get; init; } = "";
    }

    /// <summary>The escapes of Go's html.EscapeString: the text keeps its accents</summary>
    private static string Escape(string text)
    {
        var out_ = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            out_.Append(c switch
            {
                '&' => "&amp;",
                '\'' => "&#39;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&#34;",
                _ => c.ToString(),
            });
        }
        return out_.ToString();
    }

    /// <summary>Pairs of label and value, leaving out the empty values</summary>
    private static (string, string)[] Rows(params string[] pairs)
    {
        var rows = new List<(string, string)>();
        for (var i = 0; i + 1 < pairs.Length; i += 2)
        {
            if (pairs[i + 1].Trim().Length > 0)
            {
                rows.Add((pairs[i], pairs[i + 1]));
            }
        }
        return [.. rows];
    }

    private static MailMessage Compose(string to, string greeting, string link, Content c)
    {
        var tone = Tones[c.Tone];
        // Only a web link goes into an href
        var href = link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || link.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? Escape(link)
            : "#";
        var h = new StringBuilder();
        h.Append($$"""
            <!DOCTYPE html>
            <html lang="pt-BR">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="x-apple-disable-message-reformatting">
            <meta name="color-scheme" content="light">
            <meta name="supported-color-schemes" content="light">
            <title>{{Escape(c.Subject)}}</title>
            <style>
            body { margin: 0; padding: 0; -webkit-text-size-adjust: 100%; }
            @media (max-width: 600px) {
              .card { padding: 28px 22px !important; }
              .heading { font-size: 21px !important; }
            }
            </style>
            </head>
            <body style="margin:0;padding:0;background-color:#f3f4f8;">

            """);
        if (c.Paragraphs.Length > 0)
        {
            h.Append($"<div style=\"display:none;max-height:0;overflow:hidden;opacity:0;mso-hide:all;\">{Escape(c.Paragraphs[0])}")
                .Append(string.Concat(Enumerable.Repeat("&#8203;&#160;", 8))).Append("</div>\n");
        }
        h.Append($"""
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f3f4f8;">
            <tr><td align="center" style="padding:32px 12px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="max-width:560px;">
            <tr><td style="padding:0 4px 18px;{Font}font-size:22px;font-weight:700;letter-spacing:-0.3px;">
            <a href="{BrandUrl}" style="color:{Navy};text-decoration:none;">{Brand}</a>
            </td></tr>
            <tr><td class="card" style="background-color:#ffffff;border:1px solid #e3e6ef;border-top:4px solid {Navy};border-radius:12px;padding:36px 40px;{Font}color:#1f2433;">

            """);
        if (c.Eyebrow.Length > 0)
        {
            h.Append($"<p style=\"margin:0 0 10px;font-size:12px;font-weight:700;letter-spacing:0.8px;text-transform:uppercase;color:{tone.Fg};\">{Escape(c.Eyebrow)}</p>\n");
        }
        h.Append($"<h1 class=\"heading\" style=\"margin:0 0 20px;font-size:24px;line-height:1.3;font-weight:700;color:#141a2e;\">{Escape(c.Heading)}</h1>\n");
        h.Append($"<p style=\"margin:0 0 16px;font-size:16px;line-height:1.6;\">{Escape(greeting)}</p>\n");
        foreach (var paragraph in c.Paragraphs)
        {
            h.Append($"<p style=\"margin:0 0 16px;font-size:16px;line-height:1.6;\">{Escape(paragraph)}</p>\n");
        }
        if (c.Callout.Length > 0)
        {
            h.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:4px 0 20px;\"><tr>")
                .Append($"<td style=\"background-color:{tone.Bg};border-left:4px solid {tone.Border};border-radius:8px;padding:14px 16px;font-size:15px;line-height:1.55;white-space:pre-line;color:{tone.Fg};\">{Escape(c.Callout)}</td></tr></table>\n");
        }
        if (c.Details.Length > 0)
        {
            h.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:4px 0 24px;border:1px solid #e3e6ef;border-radius:8px;border-collapse:separate;\">\n");
            for (var i = 0; i < c.Details.Length; i++)
            {
                var line = i > 0 ? "border-top:1px solid #eceef4;" : "";
                h.Append($"<tr><td style=\"padding:12px 16px;font-size:14px;color:#5b6275;{line}\">{Escape(c.Details[i].Label)}</td>")
                    .Append($"<td align=\"right\" style=\"padding:12px 16px;font-size:14px;font-weight:600;color:#141a2e;{line}\">{Escape(c.Details[i].Value)}</td></tr>\n");
            }
            h.Append("</table>\n");
        }
        if (link.Length > 0)
        {
            h.Append($"""
                <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="margin:8px 0 24px;"><tr><td align="center" bgcolor="{Navy}" style="border-radius:8px;background-color:{Navy};">
                <a href="{href}" target="_blank" style="display:inline-block;padding:14px 28px;{Font}font-size:16px;font-weight:600;line-height:1;color:#ffffff;text-decoration:none;border-radius:8px;">{Escape(c.Action)}</a>
                </td></tr></table>

                """);
        }
        if (c.Note.Length > 0)
        {
            h.Append($"<p style=\"margin:0 0 8px;font-size:14px;line-height:1.6;color:#5b6275;\">{Escape(c.Note)}</p>\n");
        }
        if (link.Length > 0)
        {
            h.Append("<p style=\"margin:24px 0 0;padding-top:20px;border-top:1px solid #eceef4;font-size:13px;line-height:1.6;color:#7a8194;\">")
                .Append("Se o botão não funcionar, copie e cole este endereço no navegador:<br>")
                .Append($"<a href=\"{href}\" style=\"color:{Navy};word-break:break-all;\">{Escape(link)}</a></p>\n");
        }
        h.Append($"""
            </td></tr>
            <tr><td align="center" style="padding:24px 16px 0;{Font}font-size:12px;line-height:1.6;color:#8a90a2;">
            Este é um e-mail automático de <a href="{BrandUrl}" style="color:#8a90a2;text-decoration:underline;">{Brand}</a>; não é preciso respondê-lo.
            </td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>

            """);
        var text = new List<string> { greeting };
        text.AddRange(c.Paragraphs);
        if (c.Callout.Length > 0)
        {
            text.Add(c.Callout);
        }
        if (c.Details.Length > 0)
        {
            text.Add(string.Join('\n', c.Details.Select(d => d.Label + ": " + d.Value)));
        }
        if (link.Length > 0)
        {
            text.Add(c.Action + ": " + link);
        }
        if (c.Note.Length > 0)
        {
            text.Add(c.Note);
        }
        text.Add($"--\n{Brand} · {BrandUrl}\nEste é um e-mail automático; não é preciso respondê-lo.");
        return new MailMessage(to, c.Subject, string.Join("\n\n", text) + "\n", h.ToString());
    }

    /// <summary>The e-mail of the template; unknown templates are an error (the send is retried, then fails)</summary>
    public static MailMessage Render(string template, string to, IReadOnlyDictionary<string, string> payload)
    {
        string Get(string key) => payload.GetValueOrDefault(key) ?? "";
        var greeting = Get("name").Trim().Length > 0 ? $"Olá, {Get("name")}," : "Olá,";
        var (company, number, total, dueOn, subject) = (Get("company"), Get("number"), Get("total"), Get("dueOn"), Get("subject"));
        const string UseTheButton = "Para responder, use o botão acima: as respostas a este e-mail não são lidas.";
        const string NotYou = "Se não foi você, troque a sua senha agora e fale com o suporte.";
        var when = Get("days") == "1" ? "amanhã" : $"em {Get("days")} dias";
        var c = template switch
        {
            "welcome" => new Content("Bem-vindo à " + company, "Boas-vindas", "info", "Tudo pronto para começar",
            [
                $"A empresa {company} foi criada e você já pode usar o sistema.",
                "Cadastre os produtos e os clientes, registre as vendas, abra as ordens de serviço e acompanhe o financeiro, tudo no mesmo lugar.",
            ]) { Action = "Acessar" },
            "invite" => new Content("Convite para " + company, "Convite", "info", "Você foi convidado para " + company,
                [$"Você foi convidado para fazer parte de {company}. O convite vale por {Get("hours")} horas."])
            { Action = "Aceitar o convite", Note = "Se você não esperava este convite, ignore este e-mail." },
            "reset_password" => new Content("Redefinição de senha", "Segurança", "info", "Redefina a sua senha",
                [$"Recebemos um pedido para redefinir a sua senha. O link vale por {Get("minutes")} minutos."])
            { Action = "Redefinir a senha", Note = "Se não foi você, ignore este e-mail: a sua senha continua a mesma." },
            "company_inactive" => new Content($"{company} será excluída em {Get("days")} dias", "Importante", "danger",
                $"{company} será excluída em {Get("days")} dias", [$"Ninguém entra em {company} há {Get("inactiveDays")} dias."])
            {
                Callout = $"Se ninguém entrar até {Get("deleteOn")}, a empresa e todos os seus dados serão excluídos e não poderão ser recuperados.",
                Action = "Entrar", Note = "Para mantê-la, basta entrar no sistema.",
            },
            // The billing (10 §3.4): number, total (formatted), plan, period, dueOn, readOnlyOn
            "invoice_created" => new Content($"Fatura {number} de {company}: {total}", "Assinatura", "info", "Nova fatura disponível",
                [$"A fatura {number} de {company} está disponível. Pague por Pix, cartão ou boleto."])
            {
                Details = Rows("Fatura", number, "Plano",
                    Get("plan").Length > 0 && Get("period").Length > 0 ? $"{Get("plan")} ({Get("period")})" : Get("plan"),
                    "Valor", total, "Vencimento", dueOn),
                Action = "Pagar a fatura",
            },
            "invoice_due_soon" => new Content($"A fatura {number} de {company} vence amanhã", "Lembrete", "warning", "A fatura vence amanhã",
                [$"A fatura {number} de {company} vence amanhã, {dueOn}."])
            { Details = Rows("Fatura", number, "Valor", total, "Vencimento", dueOn), Action = "Pagar a fatura" },
            "invoice_overdue" => new Content($"A fatura {number} de {company} venceu", "Fatura vencida", "danger", "A fatura venceu",
                [$"A fatura {number} de {company} venceu em {dueOn}."])
            {
                Callout = $"Pague até {Get("readOnlyOn")} para continuar usando o sistema normalmente; depois disso, a empresa fica somente leitura.",
                Details = Rows("Fatura", number, "Valor", total, "Vencimento", dueOn), Action = "Pagar a fatura",
            },
            "subscription_read_only" => new Content(company + " está somente leitura", "Somente leitura", "danger",
                company + " está somente leitura", [$"A fatura {number} de {company} segue em aberto."])
            {
                Callout = "Até o pagamento, dá para ver e exportar os dados, mas não para gravar.",
                Details = Rows("Fatura", number, "Valor", total), Action = "Pagar a fatura",
            },
            "invoice_paid" => new Content($"Pagamento recebido: fatura {number} de {company}", "Pagamento confirmado", "success",
                "Pagamento recebido", [$"Recebemos o pagamento da fatura {number} de {company}. Obrigado!"])
            { Details = Rows("Fatura", number, "Valor", total), Action = "Ver a assinatura" },
            // The support tickets (04 §15): number, subject, category (its label), author, excerpt (of
            // the message); to the support team (support_opened, support_user_reply) and to the user
            "support_opened" => new Content($"Chamado #{number} de {company}: {subject}", "Novo chamado", "info", subject,
                [$"{Get("author")} abriu o chamado #{number} em {company}."])
            {
                Callout = Get("excerpt"), Details = Rows("Chamado", "#" + number, "Empresa", company, "Categoria", Get("category")),
                Action = "Abrir no painel",
            },
            "support_user_reply" => new Content($"Nova resposta no chamado #{number} de {company}", "Resposta do cliente", "info", subject,
                [$"{Get("author")} respondeu ao chamado #{number} de {company}."])
            { Callout = Get("excerpt"), Action = "Abrir no painel" },
            "support_reply" => new Content($"Resposta ao chamado #{number}: {subject}", "Suporte", "info", subject,
                [$"A equipe de suporte respondeu ao seu chamado #{number}."])
            { Callout = Get("excerpt"), Action = "Ver o chamado", Note = UseTheButton },
            "support_created" => new Content($"O suporte abriu o chamado #{number}: {subject}", "Suporte", "info", subject,
                [$"A equipe de suporte abriu o chamado #{number} para você, em {company}."])
            { Callout = Get("excerpt"), Action = "Ver o chamado", Note = UseTheButton },
            "support_closed" => new Content($"Chamado #{number} encerrado: {subject}", "Chamado encerrado", "success", subject,
                [$"A equipe de suporte encerrou o chamado #{number}. Esperamos ter ajudado!"])
            {
                Action = "Ver o chamado",
                Note = "Se ainda precisar de ajuda, responda ao chamado em até 7 dias para reabri-lo; depois disso, abra um novo.",
            },
            // The contact form of the website: contact_received tells SUPPORT_EMAIL; contact_reply
            // takes the whole answer of the operator to the visitor
            "contact_received" => new Content($"Novo contato #{number}: {subject}", "Formulário de contato", "info", subject,
                [$"{Get("sender")} ({Get("email")}) enviou uma mensagem pelo formulário de contato do site."])
            {
                Callout = Get("excerpt"),
                Details = Rows("Contato", "#" + number, "Nome", Get("sender"), "E-mail", Get("email"), "Telefone", Get("phone")),
                Action = "Abrir no painel",
            },
            "contact_reply" => new Content($"Re: {subject} (Contato #{number})", "Resposta ao seu contato", "info", subject,
                [$"{Get("author")}, da equipe decisao.net, respondeu à sua mensagem (#{number}):"])
            {
                Callout = Get("reply"),
                Note = $"Se quiser continuar a conversa, escreva para {(Get("replyEmail").Length > 0 ? Get("replyEmail") : "info@decisao.net")} ou envie uma nova mensagem em decisao.net.",
            },
            // The certificate A1 of the fiscal emission (11 §3): days, validUntil
            "certificate_expiring" => new Content($"O certificado digital de {company} vence {when}", "Emissão fiscal", "warning",
                "O certificado digital vence " + when,
                [$"O certificado A1 de {company} vence em {Get("validUntil")}. Depois disso, as notas fiscais não podem ser emitidas."])
            {
                Callout = "Renove o certificado com a sua certificadora e envie o novo arquivo em Configurações › Fiscal.",
                Details = Rows("Empresa", company, "Validade", Get("validUntil")), Action = "Enviar o novo certificado",
            },
            "certificate_expired" => new Content($"O certificado digital de {company} venceu", "Emissão fiscal", "danger",
                "O certificado digital venceu",
                [$"O certificado A1 de {company} venceu em {Get("validUntil")}, e as notas fiscais não podem ser emitidas até o envio de um novo."])
            { Details = Rows("Empresa", company, "Validade", Get("validUntil")), Action = "Enviar o novo certificado" },
            // The second factor of the user (02 §5.6): mfa_disabled says by whom (by),
            // mfa_recovery_used how many recovery codes are left (left)
            "mfa_enabled" => new Content("Verificação em duas etapas ativada", "Segurança", "success", "Verificação em duas etapas ativada",
            [
                "A verificação em duas etapas foi ativada na sua conta: além da senha, o código do aplicativo autenticador será pedido ao entrar.",
                "Guarde os códigos de recuperação em lugar seguro: são o único jeito de entrar se você perder o celular.",
            ])
            {
                Action = "Ver a segurança da conta",
                Note = "Se não foi você, troque a sua senha agora e fale com o proprietário da empresa.",
            },
            "mfa_disabled" => new Content("Verificação em duas etapas desativada", "Segurança", "warning", "Verificação em duas etapas desativada",
                [$"A verificação em duas etapas da sua conta foi desativada por {Get("by")}. Agora basta a senha para entrar."])
            {
                Callout = "Recomendamos ativá-la de novo: é o que protege a conta se alguém descobrir a sua senha.",
                Action = "Ativar de novo", Note = "Se você não pediu isso, troque a sua senha agora e fale com o suporte.",
            },
            "mfa_recovery_used" => new Content("Um código de recuperação foi usado", "Segurança", "warning", "Um código de recuperação foi usado",
                [$"Alguém entrou na sua conta com um código de recuperação. Restam {Get("left")} códigos."])
            {
                Callout = "Se você perdeu o celular, gere novos códigos ou reconfigure a verificação em duas etapas.",
                Action = "Ver a segurança da conta", Note = NotYou,
            },
            // The sign in with Google and Apple (02 §5.7): social_login_linked says which provider
            // (provider), social_login_disabled and _enabled by whom (by)
            "social_login_linked" => new Content($"Conta {Get("provider")} conectada", "Segurança", "success", $"Conta {Get("provider")} conectada",
                [$"A sua conta {Get("provider")} foi conectada à sua conta decisao.net: agora você também pode entrar com ela. O e-mail e a senha continuam valendo."])
            {
                Action = "Ver a segurança da conta",
                Note = "Se não foi você, desconecte a conta em Minha conta › Segurança, troque a sua senha e fale com o suporte.",
            },
            "social_login_disabled" => new Content("Login com Google e Apple desativado", "Segurança", "warning", "Login com Google e Apple desativado",
            [
                $"O login com Google e Apple da sua conta foi desativado por {Get("by")}. As contas conectadas foram desconectadas e as sessões abertas foram encerradas.",
                "Para entrar, use o seu e-mail e a sua senha.",
            ])
            {
                Action = "Ver a segurança da conta", Note = "Se você não pediu isso, fale com o proprietário da empresa ou com o suporte.",
            },
            "social_login_enabled" => new Content("Login com Google e Apple reativado", "Segurança", "success", "Login com Google e Apple reativado",
                [$"O login com Google e Apple da sua conta foi reativado por {Get("by")}. Você pode conectar as suas contas de novo em Minha conta › Segurança."])
            {
                Action = "Ver a segurança da conta", Note = "Se você não pediu isso, fale com o proprietário da empresa ou com o suporte.",
            },
            _ => throw new InvalidOperationException($"unknown e-mail template {template}"),
        };
        return Compose(to, greeting, Get("link"), c);
    }
}
