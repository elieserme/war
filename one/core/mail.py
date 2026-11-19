"""
The e-mails of the API (docs/02 §12), in Portuguese, as text and HTML. enqueue sends after the
commit of the write that asked for it, by a Celery task (retried by Celery on failure).
"""

from html import escape

from django.db import transaction

TEMPLATES = {
    "welcome": (
        "Bem-vindo à {company}",
        "A empresa {company} foi criada e você já pode usar o sistema.",
        "Acessar",
    ),
    "invite": (
        "Convite para {company}",
        "Você foi convidado para fazer parte de {company}. O convite vale por {hours} horas.",
        "Aceitar o convite",
    ),
    "reset_password": (
        "Redefinição de senha",
        "Recebemos um pedido para redefinir a sua senha. O link vale por {minutes} minutos. "
        "Se não foi você, ignore este e-mail.",
        "Redefinir a senha",
    ),
    "company_inactive": (
        "{company} será excluída em {days} dias",
        "Ninguém entra em {company} há {inactiveDays} dias. Se ninguém entrar até {deleteOn}, a empresa e todos "
        "os seus dados serão excluídos e não poderão ser recuperados. Para mantê-la, basta entrar no sistema.",
        "Entrar",
    ),
    "invoice_created": (
        "Fatura {number} de {company}: {total}",
        "A fatura {number} de {company}, do plano {plan} ({period}), no valor de {total}, vence em {dueOn}. "
        "Pague por Pix, cartão ou boleto.",
        "Pagar a fatura",
    ),
    "invoice_due_soon": (
        "A fatura {number} de {company} vence amanhã",
        "A fatura {number} de {company}, no valor de {total}, vence amanhã, {dueOn}.",
        "Pagar a fatura",
    ),
    "invoice_overdue": (
        "A fatura {number} de {company} venceu",
        "A fatura {number} de {company}, no valor de {total}, venceu em {dueOn}. Pague até {readOnlyOn} para "
        "continuar usando o sistema normalmente; depois disso, a empresa fica somente leitura.",
        "Pagar a fatura",
    ),
    "subscription_read_only": (
        "{company} está somente leitura",
        "A fatura {number} de {company}, no valor de {total}, segue em aberto. Até o pagamento, dá para ver e "
        "exportar os dados, mas não para gravar.",
        "Pagar a fatura",
    ),
    "invoice_paid": (
        "Pagamento recebido: fatura {number} de {company}",
        "Recebemos o pagamento da fatura {number} de {company}, no valor de {total}. Obrigado!",
        "Ver a assinatura",
    ),
}


class _Missing(dict):
    def __missing__(self, key):
        return ""


def render(template: str, payload: dict) -> tuple[str, str, str]:
    """The subject, the text and the HTML of the e-mail"""
    if template not in TEMPLATES:
        raise ValueError(f"unknown e-mail template {template}")
    subject, text, action = TEMPLATES[template]
    values = _Missing(payload)
    name = (payload.get("name") or "").strip()
    greeting = f"Olá, {payload['name']}," if name else "Olá,"
    subject, text = subject.format_map(values), text.format_map(values)
    link = payload.get("link", "")
    plain = f"{greeting}\n\n{text}\n\n{action}: {link}\n"
    html = f'<p>{escape(greeting)}</p><p>{escape(text)}</p><p><a href="{escape(link)}">{escape(action)}</a></p>'
    return subject, plain, html


def enqueue(to: str, template: str, payload: dict) -> None:
    """Sends the e-mail once the transaction commits"""
    from core.tasks import send_mail

    render(template, payload)  # an unknown template fails the write, not the worker
    transaction.on_commit(lambda: send_mail.delay(to, template, payload))
