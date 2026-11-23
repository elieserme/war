"""
The plans, the subscriptions and the invoices (docs/10 §3.3-3.4), ported from the Go API's
billing_test.go and invoices_test.go. Mercado Pago is a fake in place of the HTTP transport.
"""

from __future__ import annotations

import json
import threading
import time
from datetime import UTC, datetime, timedelta
from decimal import Decimal

import pytest

from billing import mercadopago, service
from billing.models import PaymentEvent, Subscription
from tests.conftest import email, find, mails, operator, unique, uuid_v7

MP_TOKEN, MP_PUBLIC_KEY, MP_SECRET = "TEST-token-e2e", "TEST-public-key-e2e", "segredo-do-webhook"


def plan(api, op, name: str, price: str, users, stores) -> str:
    body = {"code": "e2e-" + unique(), "name": name, "price": price, "maxUsers": users, "maxStores": stores}
    return api.post("/v1/platform/plans", body, op).expect(201)["id"]


def instant(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def iso(at: datetime) -> str:
    return at.astimezone(UTC).strftime("%Y-%m-%dT%H:%M:%SZ")


def subscription(company: str):
    return Subscription.objects.filter(company_id=company)


def cycle(api, company: str, moment: datetime) -> None:
    """The job of the invoices for the company at the clock given (its e-mails sent)"""
    with api.capture(execute=True):
        service.cycle(company, moment)


# ---- the plans and the limits


def test_a_signup_starts_a_trial(api):
    o = api.signup("Loja Teste")
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "trialing"
    assert sub["readOnly"] is False
    assert sub["plan"]["isDefault"] is True
    assert sub["usage"] == {"users": 1, "stores": 1, "fiscalDocuments": 0}
    left = instant(sub["trialEndsAt"]) - datetime.now(UTC)
    assert timedelta(days=13) < left < timedelta(days=15)
    plans = api.get("/v1/billing/plans", o).expect(200)
    assert len(plans) >= 3
    seller = api.member(o, "seller")
    api.get("/v1/billing/subscription", seller).expect(200)
    api.put("/v1/billing/subscription/plan", {"planId": plans[1]["id"]}, seller).problem(403, "forbidden")
    api.put("/v1/billing/subscription/plan", {"planId": uuid_v7()}, o).problem(422, "invalid_reference")


def test_the_plan_limits_users_and_stores(api):
    op, _ = operator(api)
    small = plan(api, op, "Pequeno", "10.00", 2, 1)
    big = plan(api, op, "Grande", "100.00", None, None)
    middle = plan(api, op, "Médio", "50.00", 5, 3)
    o = api.signup("Loja Limite")
    api.post(f"/v1/platform/companies/{o.company_id}/subscription/plan", {"planId": small}, op).expect(200)
    seller = api.role_id(o, "seller")
    api.post("/v1/users/invitations", {"email": email("um"), "roleIds": [seller]}, o).expect(201)
    api.post("/v1/users/invitations", {"email": email("dois"), "roleIds": [seller]}, o).problem(409, "plan_limit")
    api.post("/v1/stores", {"name": "Filial"}, o).problem(409, "plan_limit")
    # Up, in the trial: now
    up = api.put("/v1/billing/subscription/plan", {"planId": big}, o).expect(200)
    assert up["plan"]["id"] == big
    api.post("/v1/stores", {"name": "Filial"}, o).expect(201)
    api.post("/v1/users/invitations", {"email": email("dois"), "roleIds": [seller]}, o).expect(201)
    # Down to a plan the company does not fit
    api.put("/v1/billing/subscription/plan", {"planId": small}, o).problem(409, "plan_limit")
    # Paying: down waits for the end of the period; the current plan again drops it
    subscription(o.company_id).update(status="active")
    down = api.put("/v1/billing/subscription/plan", {"planId": middle}, o).expect(200)
    assert down["plan"]["id"] == big
    assert down["nextPlan"]["id"] == middle
    assert api.put("/v1/billing/subscription/plan", {"planId": big}, o).expect(200)["nextPlan"] is None
    # The operator sees it on the company
    detail = api.get("/v1/platform/companies/" + o.company_id, op).expect(200)
    assert detail["subscription"]["plan"]["name"] == "Grande"
    assert detail["subscription"]["usage"] == {"users": 3, "stores": 2, "fiscalDocuments": 0}
    assert api.get("/v1/platform/companies?q=" + o.company_id, op).expect(200)[0]["plan"] == "Grande"


def test_a_read_only_company_only_reads(api):
    op, _ = operator(api)
    o = api.signup("Loja Pendente")
    api.post("/v1/colors", {"name": "Azul"}, o).expect(201)
    # As the billing job does it: save(), whose signal drops the cached access
    row = subscription(o.company_id).get()
    row.status = "read_only"
    with api.capture(execute=True):
        row.save(update_fields=["status"])
    api.post("/v1/colors", {"name": "Verde"}, o).problem(402, "subscription_read_only")
    api.get("/v1/colors", o).expect(200)
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["readOnly"] is True
    api.put("/v1/billing/subscription/plan", {"planId": sub["plan"]["id"]}, o).expect(200)
    api.put("/v1/auth/me", {"name": "Dona Nova", "phone": "11999998888"}, o).expect(200)
    # The operator extends the trial: writes again
    trial = f"/v1/platform/companies/{o.company_id}/subscription/trial"
    api.post(trial, {"trialEndsAt": "2020-01-01T00:00:00Z"}, op).invalid("trialEndsAt")
    extended = api.post(trial, {"trialEndsAt": iso(datetime.now(UTC) + timedelta(days=10))}, op).expect(200)
    assert extended["subscription"]["status"] == "trialing"
    api.post("/v1/colors", {"name": "Verde"}, o).expect(201)
    audit = api.get(f"/v1/platform/audit?targetType=company&targetId={o.company_id}", op).expect(200)
    assert audit[0]["action"] == "subscription.trial_extended"


def test_operators_keep_the_plans(api):
    op, _ = operator(api)
    code = "e2e-" + unique()
    body = {"code": code, "name": "Plano", "price": "19.90", "maxUsers": 2, "maxStores": None}
    id_ = api.post("/v1/platform/plans", body, op).expect(201)["id"]
    api.post("/v1/platform/plans", body, op).problem(409, "duplicate")
    for field, bad in {
        "code": {"code": "Com Espaço", "name": "X", "price": "1"},
        "price": {"code": "x" + unique(), "name": "X", "price": "-1"},
        "maxUsers": {"code": "x" + unique(), "name": "X", "price": "1", "maxUsers": 0},
        "isDefault": {"code": "x" + unique(), "name": "X", "price": "1", "isDefault": True, "public": False},
    }.items():
        api.post("/v1/platform/plans", bad, op).invalid(field)
    edited = api.put(
        "/v1/platform/plans/" + id_,
        {"code": code, "name": "Plano Novo", "price": "29.90", "maxUsers": None, "active": False, "public": False},
        op,
    ).expect(200)
    assert edited["price"] == "29.90"
    assert edited["maxUsers"] is None
    assert edited["active"] is False
    # An inactive plan is not offered to the companies
    o = api.signup("Loja Planos")
    assert id_ not in [p["id"] for p in api.get("/v1/billing/plans", o).expect(200)]
    # The default is never unmarked but by marking another
    default = find(api.get("/v1/platform/plans", op).expect(200), "isDefault", "true")
    api.put(
        "/v1/platform/plans/" + default["id"],
        {"code": default["code"], "name": default["name"], "price": default["price"], "isDefault": False},
        op,
    ).invalid("isDefault")


# ---- the invoices


def test_the_invoice_cycle_of_a_trial(api):
    op, _ = operator(api)
    o = api.signup("Loja Fatura")
    end = instant(api.get("/v1/billing/subscription", o).expect(200)["trialEndsAt"])
    cycle(api, o.company_id, datetime.now(UTC))
    assert api.get("/v1/billing/invoices", o).expect(200) == []
    cycle(api, o.company_id, end - timedelta(days=5) + timedelta(hours=1))
    invoices = api.get("/v1/billing/invoices", o).expect(200)
    assert len(invoices) == 1
    inv = invoices[0]["id"]
    assert invoices[0]["status"] == "open"
    assert invoices[0]["total"] == "79.90"
    assert instant(invoices[0]["dueAt"]) == end
    assert instant(invoices[0]["periodStart"]) == end
    assert api.get("/v1/billing/subscription", o).expect(200)["openInvoice"]["id"] == inv
    assert mails(o.email, "invoice_created") == 1
    # Once per month
    cycle(api, o.company_id, end - timedelta(days=4))
    assert len(api.get("/v1/billing/invoices", o).expect(200)) == 1
    cycle(api, o.company_id, end - timedelta(hours=12))
    assert mails(o.email, "invoice_due_soon") == 1
    cycle(api, o.company_id, end + timedelta(hours=1))
    assert api.get("/v1/billing/subscription", o).expect(200)["status"] == "past_due"
    assert mails(o.email, "invoice_overdue") == 1
    api.post("/v1/colors", {"name": "Azul"}, o).expect(201)
    cycle(api, o.company_id, end + timedelta(days=7, hours=1))
    assert api.get("/v1/billing/subscription", o).expect(200)["status"] == "read_only"
    assert mails(o.email, "subscription_read_only") == 1
    api.post("/v1/colors", {"name": "Verde"}, o).problem(402, "subscription_read_only")
    # Without Mercado Pago, no payment
    api.get(f"/v1/billing/invoices/{inv}/checkout", o).problem(503, "billing_unavailable")
    # A new due date in the future: writes again
    base = f"/v1/platform/invoices/{inv}"
    api.post(base + "/due-date", {"dueAt": "2020-01-01T00:00:00Z"}, op).invalid("dueAt")
    api.post(base + "/due-date", {"dueAt": iso(datetime.now(UTC) + timedelta(days=3))}, op).expect(200)
    assert api.get("/v1/billing/subscription", o).expect(200)["status"] == "trialing"
    api.post("/v1/colors", {"name": "Verde"}, o).expect(201)
    # Paid by hand: the month starts at the end of the trial
    api.post(base + "/mark-paid", {"note": ""}, op).invalid("note")
    paid = api.post(base + "/mark-paid", {"note": "Pix na conta da empresa"}, op).expect(200)
    assert paid["status"] == "paid"
    assert paid["paymentMethod"] == "manual"
    api.post(base + "/mark-paid", {"note": "de novo"}, op).problem(409, "invoice_not_open")
    assert mails(o.email, "invoice_paid") == 1
    cycle(api, o.company_id, end + timedelta(hours=1))
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "active"
    assert instant(sub["periodStart"]) == end
    assert sub["openInvoice"] is None
    # The next month: its invoice 5 days before the period ends
    following = instant(sub["periodEnd"])
    cycle(api, o.company_id, following - timedelta(days=5) + timedelta(hours=1))
    invoices = api.get("/v1/billing/invoices", o).expect(200)
    assert len(invoices) == 2
    assert instant(invoices[0]["periodStart"]) == following
    audit = api.get(f"/v1/platform/audit?targetType=invoice&targetId={inv}", op).expect(200)
    assert audit[0]["action"] == "invoice.marked_paid"


def test_discounts_and_credits_price_the_invoice(api):
    op, _ = operator(api)
    o = api.signup("Loja Desconto")
    end = instant(api.get("/v1/billing/subscription", o).expect(200)["trialEndsAt"])
    cycle(api, o.company_id, end - timedelta(days=4))
    inv = api.get("/v1/billing/invoices", o).expect(200)[0]["id"]
    base = "/v1/platform/companies/" + o.company_id
    api.put(base + "/subscription/discount", {"percent": "150", "months": 1}, op).invalid("percent")
    api.put(base + "/subscription/discount", {"percent": "50", "months": 0}, op).invalid("months")
    detail = api.put(base + "/subscription/discount", {"percent": "50", "months": 2}, op).expect(200)
    assert detail["subscription"]["discountPercent"] == "50.00"
    invoice = api.get("/v1/billing/invoices/" + inv, o).expect(200)
    assert (invoice["discount"], invoice["total"]) == ("39.95", "39.95")
    api.post(base + "/credits", {"amount": "-1", "reason": "x"}, op).invalid("amount")
    api.post(base + "/credits", {"amount": "20", "reason": ""}, op).invalid("reason")
    api.post(base + "/credits", {"amount": "20", "reason": "Indisponibilidade em novembro"}, op).expect(200)
    invoice = api.get("/v1/billing/invoices/" + inv, o).expect(200)
    assert (invoice["creditApplied"], invoice["total"]) == ("20.00", "19.95")
    assert api.get("/v1/billing/subscription", o).expect(200)["credit"] == "0.00"
    # Enough credit pays the invoice; what is left stays for the next ones
    detail = api.post(base + "/credits", {"amount": "100", "reason": "Indicação"}, op).expect(200)
    assert detail["subscription"]["credit"] == "80.05"
    invoice = api.get("/v1/billing/invoices/" + inv, o).expect(200)
    assert (invoice["status"], invoice["paymentMethod"], invoice["total"]) == ("paid", "credit", "0.00")
    # Taking the discount away does not touch a paid invoice
    detail = api.put(base + "/subscription/discount", {"percent": None}, op).expect(200)
    assert detail["subscription"]["discountPercent"] is None
    assert api.get("/v1/billing/invoices/" + inv, o).expect(200)["total"] == "0.00"


def test_extending_the_trial_voids_its_invoice(api):
    op, _ = operator(api)
    o = api.signup("Loja Prorroga")
    subscription(o.company_id).update(trial_ends_at=datetime.now(UTC) - timedelta(days=2))
    cycle(api, o.company_id, datetime.now(UTC))
    assert api.get("/v1/billing/subscription", o).expect(200)["status"] == "past_due"
    old = api.get("/v1/billing/invoices", o).expect(200)[0]["id"]
    future = (datetime.now(UTC) + timedelta(days=20)).replace(microsecond=0)
    trial = f"/v1/platform/companies/{o.company_id}/subscription/trial"
    api.post(trial, {"trialEndsAt": iso(future)}, op).expect(200)
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "trialing"
    assert sub["openInvoice"] is None
    assert api.get("/v1/billing/invoices", o).expect(200) == []
    assert api.get("/v1/platform/invoices/" + old, op).expect(200)["status"] == "void"
    cycle(api, o.company_id, future - timedelta(days=1))
    invoices = api.get("/v1/billing/invoices", o).expect(200)
    assert len(invoices) == 1
    assert instant(invoices[0]["dueAt"]) == future
    # Paid once, the trial is over
    api.post(f"/v1/platform/invoices/{invoices[0]['id']}/mark-paid", {"note": "Boleto"}, op).expect(200)
    cycle(api, o.company_id, future + timedelta(hours=1))
    api.post(trial, {"trialEndsAt": iso(future + timedelta(hours=48))}, op).problem(409, "not_trialing")


def test_the_webhook_needs_mercado_pago(api):
    notify(api, "1", "1", "x").problem(503, "billing_unavailable")


# ---- Mercado Pago


class FakeMercadoPago:
    """Answers in place of Mercado Pago: a card token "approved..." is approved, any other rejected;
    a Pix waits until the test approves it; the payments of other ways the test makes; the refunds"""

    def __init__(self):
        self.lock = threading.Lock()
        self.created: list[dict] = []
        self.keys: list[str] = []
        self.payments: dict[str, dict] = {}
        self.refunds: list[dict] = []

    def __call__(self, method: str, url: str, headers: dict, body: bytes | None):
        if headers.get("Authorization") != "Bearer " + MP_TOKEN:
            return 401, b'{"message":"invalid token"}'
        path = url.removeprefix("https://mp.test")
        data = json.loads(body, parse_float=Decimal) if body else {}
        with self.lock:
            if method == "POST" and path == "/v1/payments":
                return self.create(data, headers.get("X-Idempotency-Key", ""))
            if method == "GET" and path.startswith("/v1/payments/"):
                payment = self.payments.get(path.rsplit("/", 1)[1])
                if payment is None:
                    return 404, b'{"message":"Payment not found"}'
                return 200, json.dumps(payment, default=str).encode()
            if method == "POST" and path.endswith("/refunds"):
                data["payment"], data["key"] = path.split("/")[3], headers.get("X-Idempotency-Key")
                self.refunds.append(data)
                return 201, json.dumps({"id": 7000 + len(self.refunds), "status": "approved"}).encode()
        return 404, b"{}"

    def create(self, body: dict, key: str):
        if str((body.get("payer") or {}).get("email", "")).endswith(".invalid"):
            return 400, b'{"message":"payer.email must be a valid email","error":"bad_request","status":400}'
        self.created.append(body)
        self.keys.append(key)
        id_ = str(2000 + len(self.created))
        payment = {
            "id": int(id_),
            "external_reference": body.get("external_reference"),
            "transaction_amount": body.get("transaction_amount"),
            "payment_method_id": body.get("payment_method_id"),
        }
        if body.get("payment_method_id") == "pix":
            payment |= {
                "status": "pending",
                "status_detail": "pending_waiting_transfer",
                "payment_type_id": "bank_transfer",
                "date_of_expiration": body.get("date_of_expiration"),
                "point_of_interaction": {
                    "transaction_data": {
                        "qr_code": "00020126pix-" + id_,
                        "qr_code_base64": "iVBORw0KGgo=",
                        "ticket_url": "https://mp.test/pix/" + id_,
                    }
                },
            }
        elif str(body.get("token", "")).startswith("approved"):
            payment |= {"status": "approved", "status_detail": "accredited", "payment_type_id": "credit_card"}
        else:
            payment |= {
                "status": "rejected",
                "status_detail": "cc_rejected_insufficient_amount",
                "payment_type_id": "credit_card",
            }
        self.payments[id_] = payment
        return 201, json.dumps(payment, default=str).encode()

    def pay(self, id_: str, invoice: str, status: str, amount: str, method: str, kind: str):
        """A payment of the invoice made another way (the panel, a second Pix)"""
        with self.lock:
            self.payments[id_] = {
                "id": int(id_),
                "status": status,
                "external_reference": invoice,
                "transaction_amount": amount,
                "payment_method_id": method,
                "payment_type_id": kind,
            }

    def approve(self, id_: str):
        """The Pix paid by the bank"""
        with self.lock:
            self.payments[id_] |= {"status": "approved", "status_detail": "accredited"}


@pytest.fixture
def mp(settings, monkeypatch) -> FakeMercadoPago:
    fake = FakeMercadoPago()
    settings.MERCADOPAGO_ACCESS_TOKEN = MP_TOKEN
    settings.MERCADOPAGO_PUBLIC_KEY = MP_PUBLIC_KEY
    settings.MERCADOPAGO_WEBHOOK_SECRET = MP_SECRET
    settings.MERCADOPAGO_API_URL = "https://mp.test"
    monkeypatch.setattr(mercadopago, "transport", fake)
    return fake


def notify(api, notification: str, payment: str, secret: str):
    """The webhook of the payment, signed with the secret"""
    request = "req-" + unique()
    body = json.dumps(
        {"id": int(notification), "type": "payment", "action": "payment.updated", "data": {"id": payment}}
    )
    return api.send(
        "POST",
        f"/v1/billing/mercadopago/webhook?data.id={payment}&type=payment",
        raw=body,
        headers={
            "x-request-id": request,
            "x-signature": mercadopago.sign(secret, request, payment, int(time.time())),
        },
    )


def test_a_payment_of_mercado_pago_pays_the_invoice(api, mp):
    op, _ = operator(api)
    o = api.signup("Loja Pix")
    seller = api.member(o, "seller")
    subscription(o.company_id).update(trial_ends_at=datetime.now(UTC) - timedelta(days=8))
    cycle(api, o.company_id, datetime.now(UTC))
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "read_only"
    inv = sub["openInvoice"]["id"]
    assert mails(o.email, "subscription_read_only") == 1
    api.post("/v1/colors", {"name": "Azul"}, o).problem(402, "subscription_read_only")
    base = "/v1/billing/invoices/" + inv
    api.get("/v1/billing/invoices", seller).problem(403, "forbidden")
    api.get(base + "/checkout", seller).problem(403, "forbidden")
    api.post(base + "/payments", {"paymentMethodId": "pix"}, seller).problem(403, "forbidden")
    # What the Payment Brick needs
    checkout = api.get(base + "/checkout", o).expect(200)
    assert checkout["publicKey"] == MP_PUBLIC_KEY
    assert checkout["amount"] == "79.90"
    assert checkout["payerEmail"] == o.email.lower()
    assert checkout["pending"] is None
    # A card refused, and what is wrong in the request
    api.post(base + "/payments", {}, o).invalid("paymentMethodId")
    api.post(base + "/payments", {"paymentMethodId": "visa"}, o).invalid("token")
    api.post(
        base + "/payments", {"paymentMethodId": "pix", "payer": {"identification": {"type": "CPF", "number": "123"}}}, o
    ).invalid("payer.identification.number")
    api.post(base + "/payments", {"paymentMethodId": "visa", "token": "refused-token-1"}, o).problem(
        422, "payment_rejected"
    )
    assert api.get(base, o).expect(200)["status"] == "open"
    # The Pix: its QR code, of the total of the invoice, made once while it can be paid
    pix = api.post(base + "/payments", {"paymentMethodId": "pix"}, o).expect(200)
    payment = pix["payment"]["id"]
    assert pix["payment"]["status"] == "pending"
    assert pix["payment"]["pix"]["qrCode"] == "00020126pix-" + payment
    assert pix["invoice"]["status"] == "open"
    created = mp.created[-1]
    assert created["transaction_amount"] == Decimal("79.9")
    assert created["external_reference"] == inv
    assert created["payer"]["email"] == o.email.lower()
    assert created["date_of_expiration"]
    assert mp.keys[-1].startswith("payment-")
    again = api.post(base + "/payments", {"paymentMethodId": "pix"}, o).expect(200)
    assert again["payment"]["id"] == payment
    assert len(mp.created) == 2  # the card refused, and the one Pix
    assert api.get(base + "/checkout", o).expect(200)["pending"]["id"] == payment
    # Not paid yet: confirm reads it, nothing changes
    assert api.post(base + "/confirm", {"paymentId": payment}, o).expect(200)["status"] == "open"
    # Paid: the webhook, signed, read from Mercado Pago, once
    mp.approve(payment)
    notify(api, "501", payment, "outro segredo").problem(401, "invalid_signature")
    notify(api, "501", payment, MP_SECRET).expect(200)
    notify(api, "501", payment, MP_SECRET).expect(200)
    assert PaymentEvent.objects.filter(external_id="501").count() == 1
    paid = api.get(base, o).expect(200)
    assert (paid["status"], paid["paymentMethod"], paid["paymentId"]) == ("paid", "pix", payment)
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "active"
    assert sub["lastPaidAt"] is not None
    api.post("/v1/colors", {"name": "Azul"}, o).expect(201)
    assert mails(o.email, "invoice_paid") == 1
    api.get(base + "/checkout", o).problem(409, "invoice_not_open")
    api.post(base + "/payments", {"paymentMethodId": "pix"}, o).problem(409, "invoice_not_open")
    # Another invoice's payment does not confirm this one
    mp.pay("1002", "01a1f000-0000-7000-8000-00000000abcd", "approved", "10.00", "visa", "credit_card")
    api.post(base + "/confirm", {"paymentId": "1002"}, o).invalid("paymentId")
    api.post(base + "/confirm", {"paymentId": payment}, o).expect(200)
    # Refunds: a part, then the rest, by Mercado Pago
    refund = f"/v1/platform/invoices/{inv}/refund"
    api.post(refund, {"amount": "100.00", "reason": "Demais"}, op).invalid("amount")
    part = api.post(refund, {"amount": "30.00", "reason": "Cobrança em dobro"}, op).expect(200)
    assert (part["status"], part["refunded"], part["refundable"]) == ("paid", "30.00", "49.90")
    assert part["refunds"][0]["mercadoPagoRefundId"] == "7001"
    rest = api.post(refund, {"reason": "Cancelou o plano"}, op).expect(200)
    assert rest["status"] == "refunded"
    assert len(rest["refunds"]) == 2
    assert len(mp.refunds) == 2
    assert mp.refunds[0]["amount"] == Decimal("30.0")
    assert mp.refunds[1]["amount"] == Decimal("49.9")
    api.post(refund, {"reason": "De novo"}, op).problem(409, "invoice_not_paid")
    assert api.get("/v1/platform/invoices?companyId=" + o.company_id, op).expect(200)[0]["status"] == "refunded"
    audit = api.get(f"/v1/platform/audit?targetType=invoice&targetId={inv}", op).expect(200)
    assert audit[0]["action"] == "invoice.refunded"
    # A second payment of an invoice no longer open goes back whole
    mp.pay("1003", inv, "approved", "79.90", "pix", "bank_transfer")
    notify(api, "502", "1003", MP_SECRET).expect(200)
    assert len(mp.refunds) == 3
    assert (mp.refunds[2]["payment"], mp.refunds[2]["key"]) == ("1003", "duplicate-1003")
    assert api.get(base, o).expect(200)["paymentId"] == payment


def test_a_card_pays_the_invoice_at_once(api, mp):
    o = api.signup("Loja Cartao")
    subscription(o.company_id).update(trial_ends_at=datetime.now(UTC) - timedelta(days=1))
    cycle(api, o.company_id, datetime.now(UTC))
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert sub["status"] == "past_due"
    base = "/v1/billing/invoices/" + sub["openInvoice"]["id"]
    # What Mercado Pago does not take is not a failure to try again
    api.post(
        base + "/payments",
        {"paymentMethodId": "master", "token": "approved-token-0", "payer": {"email": "dono@loja.invalid"}},
        o,
    ).problem(422, "payment_rejected")
    paid = api.post(
        base + "/payments",
        {
            "paymentMethodId": "master",
            "token": "approved-token-1",
            "issuerId": "25",
            "payer": {
                "email": "financeiro@loja.test",
                "identification": {"type": "CPF", "number": "123.456.789-09"},
            },
        },
        o,
    ).expect(200)
    assert paid["payment"]["status"] == "approved"
    assert paid["payment"]["pix"] is None
    assert (paid["invoice"]["status"], paid["invoice"]["paymentMethod"]) == ("paid", "credit_card")
    created = mp.created[-1]
    assert (created["token"], created["installments"], created["issuer_id"]) == ("approved-token-1", 1, 25)
    assert created["payer"]["email"] == "financeiro@loja.test"
    assert created["payer"]["identification"]["number"] == "12345678909"
    assert api.get("/v1/billing/subscription", o).expect(200)["status"] == "active"
