"""
The e-mails of the API (docs/02 §12), in Portuguese, as text and HTML. enqueue sends after the
commit of the write that asked for it, by a Celery task (retried by Celery on failure).

The HTML (core/templates/mail/message.html) is the layout of the Go API (api/internal/core/
mail.html) with the same content, under the brand of MAIL_BRAND_NAME, MAIL_BRAND_URL and
MAIL_BRAND_COLOR (taligent.com.br by default).
"""

from dataclasses import dataclass, field

from django.conf import settings
from django.db import transaction
from django.template.loader import render_to_string

# The colors of a tone: the eyebrow, the callout and its border ("info" takes the brand's)
TONES = {
    "warning": {"fg": "#8a5300", "bg": "#fff6e5", "border": "#f0b44c"},
    "danger": {"fg": "#a1261d", "bg": "#fdeeec", "border": "#e8837a"},
    "success": {"fg": "#1d6b3f", "bg": "#e9f7ef", "border": "#5fbf86"},
}


@dataclass
class Content:
    """A heading over the greeting, paragraphs, an optional callout in the color of the tone, rows
    of details (those without a value are left out), the button and a note"""

    subject: str
    eyebrow: str
    tone: str
    heading: str
    paragraphs: list[str]
    action: str
    callout: str = ""
    details: list[tuple[str, str]] = field(default_factory=list)
    note: str = ""


SUPPORT_NOTE = "Para responder, use o botão acima: as respostas a este e-mail não são lidas."


def rows(*pairs: tuple[str, str]) -> list[tuple[str, str]]:
    return [(label, value) for label, value in pairs if str(value).strip()]


def _content(template: str, get) -> Content:
    company, number, total, due_on = get("company"), get("number"), get("total"), get("dueOn")
    match template:
        case "welcome":
            return Content(
                f"Bem-vindo à {company}",
                "Boas-vindas",
                "info",
                "Tudo pronto para começar",
                [
                    f"A empresa {company} foi criada e você já pode usar o sistema.",
                    "Cadastre os produtos e os clientes, registre as vendas, abra as ordens de serviço e "
                    "acompanhe o financeiro, tudo no mesmo lugar.",
                ],
                "Acessar",
            )
        case "invite":
            return Content(
                f"Convite para {company}",
                "Convite",
                "info",
                f"Você foi convidado para {company}",
                [f"Você foi convidado para fazer parte de {company}. O convite vale por {get('hours')} horas."],
                "Aceitar o convite",
                note="Se você não esperava este convite, ignore este e-mail.",
            )
        case "reset_password":
            return Content(
                "Redefinição de senha",
                "Segurança",
                "info",
                "Redefina a sua senha",
                [f"Recebemos um pedido para redefinir a sua senha. O link vale por {get('minutes')} minutos."],
                "Redefinir a senha",
                note="Se não foi você, ignore este e-mail: a sua senha continua a mesma.",
            )
        case "company_inactive":
            title = f"{company} será excluída em {get('days')} dias"
            return Content(
                title,
                "Importante",
                "danger",
                title,
                [f"Ninguém entra em {company} há {get('inactiveDays')} dias."],
                "Entrar",
                callout=f"Se ninguém entrar até {get('deleteOn')}, a empresa e todos os seus dados serão excluídos "
                "e não poderão ser recuperados.",
                note="Para mantê-la, basta entrar no sistema.",
            )
        # The cobrança (10 §3.4): number, total (formatted), plan, period, dueOn, readOnlyOn
        case "invoice_created":
            plan = get("plan")
            if plan and get("period"):
                plan += f" ({get('period')})"
            return Content(
                f"Fatura {number} de {company}: {total}",
                "Assinatura",
                "info",
                "Nova fatura disponível",
                [f"A fatura {number} de {company} está disponível. Pague por Pix, cartão ou boleto."],
                "Pagar a fatura",
                details=rows(("Fatura", number), ("Plano", plan), ("Valor", total), ("Vencimento", due_on)),
            )
        case "invoice_due_soon":
            return Content(
                f"A fatura {number} de {company} vence amanhã",
                "Lembrete",
                "warning",
                "A fatura vence amanhã",
                [f"A fatura {number} de {company} vence amanhã, {due_on}."],
                "Pagar a fatura",
                details=rows(("Fatura", number), ("Valor", total), ("Vencimento", due_on)),
            )
        case "invoice_overdue":
            return Content(
                f"A fatura {number} de {company} venceu",
                "Fatura vencida",
                "danger",
                "A fatura venceu",
                [f"A fatura {number} de {company} venceu em {due_on}."],
                "Pagar a fatura",
                callout=f"Pague até {get('readOnlyOn')} para continuar usando o sistema normalmente; depois disso, "
                "a empresa fica somente leitura.",
                details=rows(("Fatura", number), ("Valor", total), ("Vencimento", due_on)),
            )
        case "subscription_read_only":
            return Content(
                f"{company} está somente leitura",
                "Somente leitura",
                "danger",
                f"{company} está somente leitura",
                [f"A fatura {number} de {company} segue em aberto."],
                "Pagar a fatura",
                callout="Até o pagamento, dá para ver e exportar os dados, mas não para gravar.",
                details=rows(("Fatura", number), ("Valor", total)),
            )
        case "invoice_paid":
            return Content(
                f"Pagamento recebido: fatura {number} de {company}",
                "Pagamento confirmado",
                "success",
                "Pagamento recebido",
                [f"Recebemos o pagamento da fatura {number} de {company}. Obrigado!"],
                "Ver a assinatura",
                details=rows(("Fatura", number), ("Valor", total)),
            )
        # The support tickets (docs/04 §15): to the team (SUPPORT_EMAIL) and to the user
        case "support_opened":
            return Content(
                f"Chamado #{number} de {company}: {get('subject')}",
                "Novo chamado",
                "info",
                get("subject"),
                [f"{get('author')} abriu o chamado #{number} em {company}."],
                "Abrir no painel",
                callout=get("excerpt"),
                details=rows(("Chamado", f"#{number}"), ("Empresa", company), ("Categoria", get("category"))),
            )
        case "support_user_reply":
            return Content(
                f"Nova resposta no chamado #{number} de {company}",
                "Resposta do cliente",
                "info",
                get("subject"),
                [f"{get('author')} respondeu ao chamado #{number} de {company}."],
                "Abrir no painel",
                callout=get("excerpt"),
            )
        case "support_reply":
            return Content(
                f"Resposta ao chamado #{number}: {get('subject')}",
                "Suporte",
                "info",
                get("subject"),
                [f"A equipe de suporte respondeu ao seu chamado #{number}."],
                "Ver o chamado",
                callout=get("excerpt"),
                note=SUPPORT_NOTE,
            )
        case "support_created":
            return Content(
                f"O suporte abriu o chamado #{number}: {get('subject')}",
                "Suporte",
                "info",
                get("subject"),
                [f"A equipe de suporte abriu o chamado #{number} para você, em {company}."],
                "Ver o chamado",
                callout=get("excerpt"),
                note=SUPPORT_NOTE,
            )
        case "support_closed":
            return Content(
                f"Chamado #{number} encerrado: {get('subject')}",
                "Chamado encerrado",
                "success",
                get("subject"),
                [f"A equipe de suporte encerrou o chamado #{number}. Esperamos ter ajudado!"],
                "Ver o chamado",
                note="Se ainda precisar de ajuda, responda ao chamado em até 7 dias para reabri-lo; "
                "depois disso, abra um novo.",
            )
        # The second factor of the user (docs/02 §5.6): mfa_disabled says by whom (by),
        # mfa_recovery_used how many recovery codes are left (left)
        case "mfa_enabled":
            return Content(
                "Verificação em duas etapas ativada",
                "Segurança",
                "success",
                "Verificação em duas etapas ativada",
                [
                    "A verificação em duas etapas foi ativada na sua conta: além da senha, o código do "
                    "aplicativo autenticador será pedido ao entrar.",
                    "Guarde os códigos de recuperação em lugar seguro: são o único jeito de entrar se você "
                    "perder o celular.",
                ],
                "Ver a segurança da conta",
                note="Se não foi você, troque a sua senha agora e fale com o proprietário da empresa.",
            )
        case "mfa_disabled":
            return Content(
                "Verificação em duas etapas desativada",
                "Segurança",
                "warning",
                "Verificação em duas etapas desativada",
                [
                    f"A verificação em duas etapas da sua conta foi desativada por {get('by')}. "
                    "Agora basta a senha para entrar."
                ],
                "Ativar de novo",
                callout="Recomendamos ativá-la de novo: é o que protege a conta se alguém descobrir a sua senha.",
                note="Se você não pediu isso, troque a sua senha agora e fale com o suporte.",
            )
        # The certificate A1 of the fiscal emission (docs/11 §3): days, validUntil
        case "certificate_expiring":
            when = "amanhã" if get("days") == "1" else f"em {get('days')} dias"
            return Content(
                f"O certificado digital de {company} vence {when}",
                "Emissão fiscal",
                "warning",
                f"O certificado digital vence {when}",
                [
                    f"O certificado A1 de {company} vence em {get('validUntil')}. "
                    "Depois disso, as notas fiscais não podem ser emitidas."
                ],
                "Enviar o novo certificado",
                callout="Renove o certificado com a sua certificadora e envie o novo arquivo em "
                "Configurações › Fiscal.",
                details=rows(("Empresa", company), ("Validade", get("validUntil"))),
            )
        case "certificate_expired":
            return Content(
                f"O certificado digital de {company} venceu",
                "Emissão fiscal",
                "danger",
                "O certificado digital venceu",
                [
                    f"O certificado A1 de {company} venceu em {get('validUntil')}, e as notas fiscais não podem "
                    "ser emitidas até o envio de um novo."
                ],
                "Enviar o novo certificado",
                details=rows(("Empresa", company), ("Validade", get("validUntil"))),
            )
        case "mfa_recovery_used":
            return Content(
                "Um código de recuperação foi usado",
                "Segurança",
                "warning",
                "Um código de recuperação foi usado",
                [f"Alguém entrou na sua conta com um código de recuperação. Restam {get('left')} códigos."],
                "Ver a segurança da conta",
                callout="Se você perdeu o celular, gere novos códigos ou reconfigure a verificação em duas etapas.",
                note="Se não foi você, troque a sua senha agora e fale com o suporte.",
            )
    raise ValueError(f"unknown e-mail template {template}")


def _safe_link(link: str) -> str:
    """Only a web address or a path goes in the button"""
    return link if link.startswith(("https://", "http://", "/")) else ""


def render(template: str, payload: dict) -> tuple[str, str, str]:
    """The subject, the text and the HTML of the e-mail"""
    get = lambda key: str(payload.get(key) or "")  # noqa: E731
    c = _content(template, get)
    name = get("name").strip()
    greeting = f"Olá, {payload['name']}," if name else "Olá,"
    link = _safe_link(get("link"))
    brand, brand_url, color = settings.MAIL_BRAND_NAME, settings.MAIL_BRAND_URL, settings.MAIL_BRAND_COLOR
    tone = TONES.get(c.tone, {"fg": color, "bg": "#eef1fb", "border": color})
    html = render_to_string(
        "mail/message.html",
        {
            "subject": c.subject,
            "brand": brand,
            "brand_url": brand_url,
            "color": color,
            "tone": tone,
            "preheader": c.paragraphs[0] if c.paragraphs else "",
            "eyebrow": c.eyebrow,
            "heading": c.heading,
            "greeting": greeting,
            "paragraphs": c.paragraphs,
            "callout": c.callout,
            "details": c.details,
            "action": c.action,
            "link": link,
            "note": c.note,
        },
    )
    text = [greeting, *c.paragraphs]
    if c.callout:
        text.append(c.callout)
    if c.details:
        text.append("\n".join(f"{label}: {value}" for label, value in c.details))
    if link:
        text.append(f"{c.action}: {link}")
    if c.note:
        text.append(c.note)
    text.append(f"--\n{brand} · {brand_url}\nEste é um e-mail automático; não é preciso respondê-lo.")
    return c.subject, "\n\n".join(text) + "\n", html


def enqueue(to: str, template: str, payload: dict) -> None:
    """Sends the e-mail once the transaction commits"""
    from core.tasks import send_mail

    render(template, payload)  # an unknown template fails the write, not the worker
    transaction.on_commit(lambda: send_mail.delay(to, template, payload))
