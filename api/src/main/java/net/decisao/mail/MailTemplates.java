package net.decisao.mail;

import java.util.Map;

import io.quarkus.mailer.Mail;

// The e-mails of email_outbox.template, in Portuguese, as text and HTML
public final class MailTemplates {

    private MailTemplates() {
    }

    public static Mail render(String template, String to, Map<String, String> payload) {
        String name = payload.getOrDefault("name", "");
        String greeting = name.isBlank() ? "Olá," : "Olá, " + name + ",";
        String link = payload.getOrDefault("link", "");
        return switch (template) {
            case "welcome" -> mail(to, "Bem-vindo à " + payload.get("company"), greeting,
                    "A empresa " + payload.get("company") + " foi criada e você já pode usar o sistema.",
                    "Acessar", link);
            case "invite" -> mail(to, "Convite para " + payload.get("company"), greeting,
                    "Você foi convidado para fazer parte de " + payload.get("company") + ". O convite vale por "
                            + payload.get("hours") + " horas.",
                    "Aceitar o convite", link);
            case "reset_password" -> mail(to, "Redefinição de senha", greeting,
                    "Recebemos um pedido para redefinir a sua senha. O link vale por " + payload.get("minutes")
                            + " minutos. Se não foi você, ignore este e-mail.",
                    "Redefinir a senha", link);
            default -> throw new IllegalArgumentException("Unknown e-mail template " + template);
        };
    }

    private static Mail mail(String to, String subject, String greeting, String text, String action, String link) {
        String html = "<p>" + escape(greeting) + "</p><p>" + escape(text) + "</p><p><a href=\"" + escape(link) + "\">"
                + escape(action) + "</a></p>";
        return new Mail()
                .addTo(to)
                .setSubject(subject)
                .setText(greeting + "\n\n" + text + "\n\n" + action + ": " + link + "\n")
                .setHtml(html);
    }

    private static String escape(String value) {
        return value.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;");
    }
}
