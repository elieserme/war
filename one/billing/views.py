"""
/v1/billing (docs/10 §3.3-3.4): every member reads the subscription (the clients warn about the end
of the trial and the read only); the owner (billing.manage) changes the plan and pays the invoices.
These routes write even when the company is read only, to pay. The webhook of Mercado Pago is
public, signed.
"""

from __future__ import annotations

import json
import re
from datetime import timedelta
from decimal import Decimal

from django.conf import settings
from django.db import IntegrityError, transaction
from django.urls import path

from billing import mercadopago, payments, service
from billing.models import Invoice, PaymentEvent, Plan
from core import access, problems
from core.audit import now
from core.http import body_of, ok, origin_of, page_response, paging, required
from core.ids import parse_uuid, path_id
from core.resources import View

PAYMENT_ID = re.compile(r"^[0-9]{1,30}$")
METHOD = re.compile(r"^[a-z_]{2,30}$")
TOKEN = re.compile(r"^[A-Za-z0-9_-]{8,200}$")
DOCUMENT = re.compile(r"^[0-9]{11}$|^[0-9]{14}$")


def member(request):
    """The caller with an active membership"""
    caller = access.authenticate(request)
    tenant = caller.company()
    if not caller.access.active:
        raise problems.forbidden(access.INACTIVE, "O acesso a esta empresa está suspenso.")
    return caller, tenant


def manager(request):
    caller, tenant = member(request)
    caller.require("billing.manage")
    return caller, tenant


class SubscriptionView(View):
    def get(self, request):
        _, tenant = member(request)
        s = service.load(tenant)
        if s is None:
            raise problems.not_found()
        return ok(service.subscription_view(s))


class Plans(View):
    """The active public plans, the cheapest first"""

    def get(self, request):
        member(request)
        plans = Plan.objects.filter(active=True, public=True).order_by("sort_order", "price")
        return ok([service.plan_view(p) for p in plans])


def plan_id_of(body) -> object:
    value = required(body).get("planId")
    if value is None:
        raise problems.invalid("planId", "não deve ser nulo")
    parsed = parse_uuid(value) if isinstance(value, str) else None
    if parsed is None:
        raise problems.bad_request("JSON inválido: o valor de 'planId' deve ser um UUID.")
    return parsed


class ChangePlan(View):
    """
    PUT /v1/billing/subscription/plan (billing.manage): in the trial, or to a plan that costs as
    much or more, now; to a cheaper one, at the end of the period (nextPlan). Either way the usage
    must fit. The current plan again cancels a change scheduled.
    """

    def put(self, request):
        caller, tenant = member(request)
        plan_id = plan_id_of(body_of(request))
        caller.require("billing.manage")
        with transaction.atomic():
            moment = now()
            s = service.load(tenant, lock=True)
            if s is None:
                raise problems.not_found()
            if s.status == "canceled":
                raise problems.conflict("subscription_canceled", "A assinatura foi cancelada. Fale com o suporte.")
            target = Plan.objects.filter(id=plan_id, active=True, public=True).first()
            if target is None:
                raise problems.invalid_reference("planId")
            r = s.row
            if target.id == r.plan_id:
                r.next_plan = None
            elif s.status == "trialing" or service.amount(target.price) >= service.amount(r.plan.price):
                service.fits(target, s.users, s.stores)
                r.plan, r.next_plan = target, None
            else:
                service.fits(target, s.users, s.stores)
                r.next_plan = target
            r.updated_at = moment
            r.save(update_fields=["plan", "next_plan", "updated_at"])
            # The open invoice follows the plan of the next month
            service.reprice(service.load(tenant), moment)
            s = service.load(tenant)
        return ok(service.subscription_view(s))


class Invoices(View):
    """The invoices of the company (billing.manage), the newest first"""

    def get(self, request):
        _, tenant = manager(request)
        origin = origin_of(request)
        page, size = paging(origin)
        query = service.invoices().filter(company_id=tenant).exclude(status="void")
        total = query.count()
        rows = query.order_by("-period_start", "-number")[page * size : page * size + size]
        return page_response(origin, [service.invoice_view(i) for i in rows], page, size, total)


def invoice_of(tenant: str, id: str) -> Invoice:
    inv = service.load_invoice(path_id(id), tenant)
    if inv is None:
        raise problems.not_found()
    return inv


class InvoiceView(View):
    def get(self, request, id):
        _, tenant = manager(request)
        return ok(service.invoice_detail(invoice_of(tenant, id)))


def not_open(inv: Invoice) -> problems.Problem:
    return problems.conflict("invoice_not_open", f"A fatura {inv.number} não está em aberto.")


def client() -> mercadopago.MercadoPago:
    """The client, or 503 billing_unavailable without the token or the public key"""
    mp = mercadopago.client()
    if mp is None or not settings.MERCADOPAGO_PUBLIC_KEY:
        raise mercadopago.unavailable()
    return mp


def payment_view(p: dict) -> dict:
    """A payment as the frontend shows it: a Pix with its QR code"""
    pix = None
    data = (p.get("point_of_interaction") or {}).get("transaction_data") or {}
    if mercadopago.method(p) == "pix" and data.get("qr_code"):
        pix = {
            "qrCode": data.get("qr_code"),
            "qrCodeBase64": data.get("qr_code_base64"),
            "ticketUrl": data.get("ticket_url"),
            "expiresAt": expiration(p),
        }
    return {
        "id": mercadopago.payment_id(p),
        "status": p.get("status"),
        "statusDetail": p.get("status_detail"),
        "paymentMethod": mercadopago.method(p),
        "pix": pix,
    }


def expiration(p: dict):
    from core.json import instant
    from core.spec import parse_instant

    at = parse_instant(p.get("date_of_expiration") or "")
    return instant(at) if at else None


def waiting_pix(mp, inv: Invoice) -> dict | None:
    """The Pix of the invoice still to be paid (its total, a few minutes left), so the owner sees
    the same QR code again; a Pix paid meanwhile pays the invoice"""
    from core.spec import parse_instant

    if inv.pending_payment_id is None:
        return None
    p = mp.get_payment(inv.pending_payment_id)
    if p.get("status") == "approved":
        payments.sync(p)
        return p
    expires = parse_instant(p.get("date_of_expiration") or "")
    if (
        mercadopago.method(p) != "pix"
        or p.get("status") != "pending"
        or Decimal(str(p.get("transaction_amount") or 0)) != service.amount(inv.total)
        or expires is None
        or expires < now() + timedelta(minutes=2)
    ):
        return None
    return p


class Checkout(View):
    """What the Payment Brick needs to pay the open invoice, and the Pix still waiting"""

    def get(self, request, id):
        caller, tenant = manager(request)
        inv = invoice_of(tenant, id)
        if inv.status != "open":
            raise not_open(inv)
        mp = client()
        pending = waiting_pix(mp, inv)
        return ok(
            {
                "publicKey": settings.MERCADOPAGO_PUBLIC_KEY,
                "amount": service.money(inv.total),
                "payerEmail": caller.email,
                "pending": payment_view(pending) if pending and pending.get("status") != "approved" else None,
            }
        )


def read_payment(body: dict, caller) -> dict:
    """The request checked, as the client of Mercado Pago takes it"""
    errors: dict[str, list[str]] = {}
    out = {"email": caller.email, "paymentMethodId": ""}

    def add(field, message):
        errors.setdefault(field, []).append(message)

    method = body.get("paymentMethodId")
    if not isinstance(method, str) or not METHOD.match(method):
        add("paymentMethodId", "deve ser pix ou a bandeira do cartão")
    else:
        out["paymentMethodId"] = method
    if out["paymentMethodId"] not in ("pix", ""):
        token = body.get("token")
        if not isinstance(token, str) or not TOKEN.match(token):
            add("token", "deve ser o token do cartão")
        else:
            out["token"] = token
        issuer = body.get("issuerId")
        if isinstance(issuer, str) and issuer:
            if not PAYMENT_ID.match(issuer):
                add("issuerId", "deve ser um número")
            out["issuerId"] = issuer
    payer = body.get("payer")
    if isinstance(payer, dict):
        address = payer.get("email")
        if isinstance(address, str) and address:
            if "@" not in address or len(address) > 254:
                add("payer.email", "deve ser um e-mail")
            out["email"] = address.strip()
        identification = payer.get("identification")
        number = identification.get("number") if isinstance(identification, dict) else None
        if isinstance(number, str) and number:
            digits = "".join(c for c in number if c.isdigit())
            if not DOCUMENT.match(digits):
                add("payer.identification.number", "deve ser um CPF ou um CNPJ")
            out["documentType"] = "CNPJ" if len(digits) == 14 else "CPF"
            out["documentNumber"] = digits
    if errors:
        raise problems.validation(errors)
    return out


REASONS = {
    "cc_rejected_insufficient_amount": "O cartão não tem limite para este valor.",
    "cc_rejected_bad_filled_security_code": "O código de segurança do cartão não confere.",
    "cc_rejected_bad_filled_date": "A validade do cartão não confere.",
    "cc_rejected_bad_filled_card_number": "O número do cartão não confere.",
    "cc_rejected_bad_filled_other": "Confira os dados do cartão.",
    "cc_rejected_call_for_authorize": "O banco do cartão pede que você autorize o pagamento. Ligue para ele e tente "
    "de novo.",
    "cc_rejected_card_disabled": "O cartão está desativado. Fale com o banco ou use outro.",
    "cc_rejected_duplicated_payment": "Um pagamento igual acabou de ser feito. Use outro cartão ou aguarde.",
    "cc_rejected_high_risk": "O pagamento foi recusado pela análise de segurança. Tente Pix ou outro cartão.",
    "cc_rejected_max_attempts": "Muitas tentativas com este cartão. Use outro ou Pix.",
}


def rejected(p: dict) -> problems.Problem:
    reason = REASONS.get(p.get("status_detail") or "", "O pagamento foi recusado. Tente outro cartão ou Pix.")
    return problems.Problem(422, "payment_rejected", "Pagamento recusado", reason)


def payment_answer(tenant: str, inv_id, p: dict):
    inv = service.load_invoice(inv_id, tenant)
    return ok({"payment": payment_view(p), "invoice": service.invoice_detail(inv)})


class Payments(View):
    """
    POST /v1/billing/invoices/{id}/payments (billing.manage): the card is paid now (approved: the
    invoice is paid; rejected: 422 payment_rejected); a Pix answers its QR code, kept in
    pending_payment_id and shown again while it can be paid. X-Idempotency-Key (a uuid) makes a
    retry the same payment.
    """

    def post(self, request, id):
        caller, tenant = manager(request)
        inv = invoice_of(tenant, id)
        body = required(body_of(request))
        wanted = read_payment(body, caller)
        if inv.status != "open":
            raise not_open(inv)
        mp = client()
        if wanted["paymentMethodId"] == "pix":
            pending = waiting_pix(mp, inv)
            if pending is not None:
                return payment_answer(tenant, inv.id, pending)
        key = request.headers.get("X-Idempotency-Key", "")
        if parse_uuid(key) is None:
            from core.ids import new_id

            key = str(new_id())
        p = mp.create_payment(inv, wanted, "payment-" + key)
        if p.get("status") == "approved":
            payments.sync(p)
        elif mercadopago.waiting(p):
            Invoice.objects.filter(id=inv.id, status="open").update(
                pending_payment_id=mercadopago.payment_id(p), updated_at=now()
            )
        else:
            raise rejected(p)
        return payment_answer(tenant, inv.id, p)


class Confirm(View):
    """While a Pix (or a card in review) waits, the frontend asks the API to read the payment from
    Mercado Pago, without waiting for the webhook"""

    def post(self, request, id):
        _, tenant = manager(request)
        inv = invoice_of(tenant, id)
        body = required(body_of(request))
        payment = body.get("paymentId")
        if not isinstance(payment, str) or not PAYMENT_ID.match(payment):
            raise problems.invalid("paymentId", "deve ser o número do pagamento")
        p = client().get_payment(payment)
        if p.get("external_reference") != str(inv.id):
            raise problems.invalid("paymentId", "não é um pagamento desta fatura")
        payments.sync(p)
        inv = service.load_invoice(inv.id, tenant)
        return ok(service.invoice_detail(inv) | {"paymentStatus": p.get("status")})


def text(value) -> str:
    return "" if value is None else str(value).strip()


class Webhook(View):
    """
    POST /v1/billing/mercadopago/webhook, public: signed (x-signature) when
    MERCADOPAGO_WEBHOOK_SECRET is set. Each notification is kept in payment_event once; the payment
    is read from Mercado Pago, never taken from the body. An error answers 5xx, so Mercado Pago
    tries again.
    """

    authentication_classes = ()

    def post(self, request):
        mp = mercadopago.client()
        if mp is None:
            raise mercadopago.unavailable()
        raw = request._request.body
        body = {}
        if raw.strip():
            try:
                body = json.loads(raw)
            except ValueError:
                raise problems.bad_request("O corpo não é um JSON.") from None
            if not isinstance(body, dict):
                body = {}
        query = request._request.GET
        data = body.get("data") if isinstance(body.get("data"), dict) else {}
        data_id = query.get("data.id", text(data.get("id")))
        topic = query.get("type", text(body.get("type")))
        if not topic:
            # The old IPN: ?topic=payment&id=...
            topic, data_id = query.get("topic", ""), query.get("id", data_id)
        request_id = request.headers.get("x-request-id", "")
        secret = settings.MERCADOPAGO_WEBHOOK_SECRET
        if secret and not mercadopago.signature_valid(
            secret, request.headers.get("x-signature", ""), request_id, data_id
        ):
            raise problems.Problem(
                401, "invalid_signature", "Assinatura inválida", "A assinatura da notificação não confere."
            )
        external = text(body.get("id")) or ":".join([topic, data_id, text(body.get("action")), request_id])
        try:
            with transaction.atomic():
                event = PaymentEvent.objects.create(
                    provider="mercadopago",
                    external_id=external,
                    topic=topic[:50],
                    resource_id=data_id[:100] or None,
                    payload=body,
                    received_at=now(),
                )
        except IntegrityError:
            event = PaymentEvent.objects.get(provider="mercadopago", external_id=external)
            if event.processed_at is not None:
                return ok({"received": True})

        def done(note: str, failure: Exception | None):
            PaymentEvent.objects.filter(id=event.id).update(
                processed_at=None if failure else now(), error=str(failure) if failure else (note or None)
            )
            if failure is not None:
                raise failure
            return ok({"received": True})

        if topic != "payment" or not data_id:
            return done("ignored", None)
        try:
            p = mp.get_payment(data_id)
            _, note = payments.sync(p)
        except Exception as error:  # noqa: BLE001 (kept on the event, answered 5xx)
            return done("", error)
        return done(note, None)


urlpatterns = [
    path("v1/billing/subscription", SubscriptionView.as_view()),
    path("v1/billing/plans", Plans.as_view()),
    path("v1/billing/subscription/plan", ChangePlan.as_view()),
    path("v1/billing/invoices", Invoices.as_view()),
    path("v1/billing/invoices/<str:id>", InvoiceView.as_view()),
    path("v1/billing/invoices/<str:id>/checkout", Checkout.as_view()),
    path("v1/billing/invoices/<str:id>/payments", Payments.as_view()),
    path("v1/billing/invoices/<str:id>/confirm", Confirm.as_view()),
    path("v1/billing/mercadopago/webhook", Webhook.as_view()),
]
