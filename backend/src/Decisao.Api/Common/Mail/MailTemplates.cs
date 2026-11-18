using System.Text;

namespace Decisao.Api.Common.Mail;

/// <summary>An e-mail ready to send: in Portuguese, as text and HTML</summary>
public sealed record MailMessage(string To, string Subject, string Text, string Html);

/// <summary>The e-mails of email_outbox.template (03 §11)</summary>
public static class MailTemplates
{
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

    private static MailMessage Compose(string to, string subject, string greeting, string text, string action, string link) =>
        new(to, subject, $"{greeting}\n\n{text}\n\n{action}: {link}\n",
            $"<p>{Escape(greeting)}</p><p>{Escape(text)}</p><p><a href=\"{Escape(link)}\">{Escape(action)}</a></p>");

    /// <summary>The e-mail of the template; unknown templates are an error (the send is retried, then fails)</summary>
    public static MailMessage Render(string template, string to, IReadOnlyDictionary<string, string> payload)
    {
        string Get(string key) => payload.GetValueOrDefault(key) ?? "";
        var greeting = Get("name").Trim().Length > 0 ? $"Olá, {Get("name")}," : "Olá,";
        var link = Get("link");
        return template switch
        {
            "welcome" => Compose(to, "Bem-vindo à " + Get("company"), greeting,
                $"A empresa {Get("company")} foi criada e você já pode usar o sistema.", "Acessar", link),
            "invite" => Compose(to, "Convite para " + Get("company"), greeting,
                $"Você foi convidado para fazer parte de {Get("company")}. O convite vale por {Get("hours")} horas.", "Aceitar o convite", link),
            "reset_password" => Compose(to, "Redefinição de senha", greeting,
                $"Recebemos um pedido para redefinir a sua senha. O link vale por {Get("minutes")} minutos. Se não foi você, ignore este e-mail.",
                "Redefinir a senha", link),
            "company_inactive" => Compose(to, $"{Get("company")} será excluída em {Get("days")} dias", greeting,
                $"Ninguém entra em {Get("company")} há {Get("inactiveDays")} dias. Se ninguém entrar até {Get("deleteOn")}, a empresa e todos os seus dados serão excluídos e não poderão ser recuperados. Para mantê-la, basta entrar no sistema.",
                "Entrar", link),
            // The billing (docs/10 §3.4): number, total (formatted), plan, period, dueOn, readOnlyOn
            "invoice_created" => Compose(to, $"Fatura {Get("number")} de {Get("company")}: {Get("total")}", greeting,
                $"A fatura {Get("number")} de {Get("company")}, do plano {Get("plan")} ({Get("period")}), no valor de {Get("total")}, vence em {Get("dueOn")}. Pague por Pix, cartão ou boleto.",
                "Pagar a fatura", link),
            "invoice_due_soon" => Compose(to, $"A fatura {Get("number")} de {Get("company")} vence amanhã", greeting,
                $"A fatura {Get("number")} de {Get("company")}, no valor de {Get("total")}, vence amanhã, {Get("dueOn")}.",
                "Pagar a fatura", link),
            "invoice_overdue" => Compose(to, $"A fatura {Get("number")} de {Get("company")} venceu", greeting,
                $"A fatura {Get("number")} de {Get("company")}, no valor de {Get("total")}, venceu em {Get("dueOn")}. Pague até {Get("readOnlyOn")} para continuar usando o sistema normalmente; depois disso, a empresa fica somente leitura.",
                "Pagar a fatura", link),
            "subscription_read_only" => Compose(to, Get("company") + " está somente leitura", greeting,
                $"A fatura {Get("number")} de {Get("company")}, no valor de {Get("total")}, segue em aberto. Até o pagamento, dá para ver e exportar os dados, mas não para gravar.",
                "Pagar a fatura", link),
            "invoice_paid" => Compose(to, $"Pagamento recebido: fatura {Get("number")} de {Get("company")}", greeting,
                $"Recebemos o pagamento da fatura {Get("number")} de {Get("company")}, no valor de {Get("total")}. Obrigado!",
                "Ver a assinatura", link),
            _ => throw new InvalidOperationException($"unknown e-mail template {template}"),
        };
    }
}
